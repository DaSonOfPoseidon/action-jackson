using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// A booking the edge queued while the API was down and sends again (X-Edge-Replay, with the edge's key, and an Idempotency-Key). The
// customer was told "received" at the edge, so a refusal for the time alone (taken, past, closed, off the hours) must not turn the
// request away: it is saved as NeedsReview, which holds no time, and the admin and the customer are told. Every other refusal is
// answered as it is today and kept in offline_refusals.
public class BookingReplayTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    // The host's clock is 2026-11-23 12:00 UTC (06:00 in Chicago).
    private const string ReceivedAt = "2026-11-23T10:15:30Z";

    private readonly FormsHost host = new(database);

    public void Dispose() => host.Dispose();

    private static string NewKey() => Guid.NewGuid().ToString("D");

    private Task<HttpResponseMessage> Replay(JsonNode body, string? key, string? client = null, string path = Bookings.Path, string receivedAt = ReceivedAt) =>
        host.Post(
            path,
            body,
            client,
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, receivedAt);
                if (key is not null)
                {
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                }
            });

    private async Task<List<Appointment>> AppointmentsOf(Quoted quote)
    {
        await using var lan = database.Lan();
        return await lan.Appointments.AsNoTracking().Include(a => a.History).Where(a => a.QuoteId == quote.QuoteId).ToListAsync();
    }

    private async Task<List<OfflineRefusal>> Refusals(string? key = null, string? email = null)
    {
        await using var lan = database.Lan();
        return await lan.OfflineRefusals
            .AsNoTracking()
            .Where(r => (key == null || r.IdempotencyKey == key) && (email == null || r.Email == email))
            .ToListAsync();
    }

    private async Task<List<string>> Templates(Quoted quote)
    {
        await using var core = database.Core();
        return await core.EmailOutbox
            .Where(m => m.ToAddress == quote.Email || (m.Subject.Contains(quote.Number) && m.ToAddress == FormsHost.AdminAddress))
            .Select(m => m.Template)
            .OrderBy(t => t)
            .ToListAsync();
    }

    [DbFact]
    public async Task An_open_time_is_booked_as_scheduled_with_the_usual_emails_and_the_answer_says_so()
    {
        var quote = await Bookings.NewQuote(database);
        var date = Bookings.NextDay(database);
        var key = NewKey();

        using var response = await Replay(Bookings.Body(quote, date), key);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await FormsHost.Json(response);
        Assert.Equal("Scheduled", body.GetProperty("status").GetString());
        Assert.Empty(FormsHost.KeptValues(response));
        Assert.Equal(quote.Number, body.GetProperty("reference").GetString());
        var appointment = Assert.Single(await AppointmentsOf(quote));
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.Equal(["booking-admin", "booking-confirmation"], await Templates(quote));
        Assert.Empty(await Refusals(key: key));
    }

    [DbFact]
    public async Task An_ordinary_booking_answers_exactly_what_it_did_before_with_no_status_member()
    {
        var quote = await Bookings.NewQuote(database);

        using var response = await host.Post(Bookings.Path, Bookings.Body(quote, Bookings.NextDay(database)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var names = (await FormsHost.Json(response)).EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(["reference", "kind", "startsAt", "endsAt"], names);
    }

    [DbFact]
    public async Task A_replay_without_a_key_is_a_400_on_the_header_and_is_kept()
    {
        var quote = await Bookings.NewQuote(database);

        using var response = await Replay(Bookings.Body(quote, Bookings.NextDay(database)), key: null);

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        Assert.Empty(await AppointmentsOf(quote));
        var row = Assert.Single(await Refusals(email: quote.Email));
        Assert.Equal("booking", row.Kind);
        Assert.Null(row.IdempotencyKey);
        Assert.Contains(quote.Number, row.Body);
    }

    // A booking's limit is five per 15 minutes per client IP, and the whole queue arrives from one address.
    [DbFact]
    public async Task Replays_skip_the_booking_limit_and_leave_an_ordinary_clients_budget_alone()
    {
        var client = FormsHost.NewClient();
        for (var i = 0; i < 7; i++)
        {
            var quote = await Bookings.NewQuote(database);
            using var response = await Replay(Bookings.Body(quote, Bookings.NextDay(database)), NewKey(), client);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        for (var i = 0; i < 5; i++)
        {
            var quote = await Bookings.NewQuote(database);
            using var own = await host.Post(Bookings.Path, Bookings.Body(quote, Bookings.NextDay(database)), client);
            Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        }

        var last = await Bookings.NewQuote(database);
        using var over = await host.Post(Bookings.Path, Bookings.Body(last, Bookings.NextDay(database)), client);
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
    }

    [DbFact]
    public async Task A_taken_time_is_saved_as_needs_review_at_the_requested_time_and_holds_nothing()
    {
        var date = Bookings.NextDay(database);
        await Bookings.Existing(database, date, 9, 2);
        var quote = await Bookings.NewQuote(database);
        var key = NewKey();
        var body = Bookings.Body(quote, date, "09:00");

        using var response = await Replay(body, key);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var answer = await FormsHost.Json(response);
        Assert.Equal("NeedsReview", answer.GetProperty("status").GetString());
        Assert.Empty(FormsHost.KeptValues(response));
        Assert.Equal(quote.Number, answer.GetProperty("reference").GetString());
        var appointment = Assert.Single(await AppointmentsOf(quote));
        Assert.Equal(AppointmentStatus.NeedsReview, appointment.Status);
        Assert.Equal(BusinessTime.ToInstant(date, new TimeOnly(9, 0)), appointment.StartsAt);
        Assert.Equal(appointment.StartsAt.AddHours(2), appointment.EndsAt);
        Assert.False(AppointmentStatuses.IsBlocking(appointment.Status));
        var history = Assert.Single(appointment.History);
        Assert.Equal("customer", history.Actor);
        Assert.Null(history.FromStatus);
        Assert.Equal(AppointmentStatus.NeedsReview, history.ToStatus);
        Assert.Equal(appointment.StartsAt, history.ToStartsAt);
        Assert.Empty(await Refusals(key: key));

        // The same request sent again is the first answer, not a second row or second emails.
        using var again = await Replay(body, key);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.True(again.Headers.Contains("Idempotent-Replayed"));
        Assert.Empty(FormsHost.KeptValues(again));
        Assert.Equal("NeedsReview", (await FormsHost.Json(again)).GetProperty("status").GetString());
        Assert.Single(await AppointmentsOf(quote));
        Assert.Equal(["booking-review", "booking-review-admin"], await Templates(quote));
    }

    [DbFact]
    public async Task A_needs_review_booking_tells_the_admin_it_needs_review_and_the_customer_that_it_is_not_booked_yet()
    {
        var date = Bookings.NextDay(database);
        await Bookings.Existing(database, date, 9, 2);
        var quote = await Bookings.NewQuote(database);

        using var response = await Replay(Bookings.Body(quote, date, "09:00"), NewKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await using var core = database.Core();
        var customer = await core.EmailOutbox.SingleAsync(m => m.ToAddress == quote.Email);
        var admin = await core.EmailOutbox.SingleAsync(m => m.Template == "booking-review-admin" && m.Subject.Contains(quote.Number));
        Assert.Equal("booking-review", customer.Template);
        Assert.Contains("received your request", customer.TextBody);
        Assert.Contains("contact you", customer.TextBody);
        Assert.DoesNotContain("Confirmed", customer.TextBody);
        Assert.DoesNotContain("successfully scheduled", customer.TextBody);
        Assert.DoesNotContain("has been scheduled", customer.TextBody);
        Assert.Equal(FormsHost.AdminAddress, admin.ToAddress);
        Assert.Contains("Needs Review", admin.Subject);
        Assert.Contains("needs review", admin.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(EmailStatus.Pending, admin.Status);
    }

    [DbTheory]
    [InlineData("past")]
    [InlineData("too-far")]
    [InlineData("blackout")]
    [InlineData("off-grid")]
    [InlineData("closed-hours")]
    [InlineData("whole-home-not-at-opening")]
    [InlineData("whole-home-day-taken")]
    [InlineData("today-already-started")]
    public async Task Every_refusal_for_the_time_alone_is_a_needs_review(string reason)
    {
        var date = Bookings.NextDay(database);
        var kind = BookingKinds.Survey;
        var quoteKind = QuoteKinds.DropsOnly;
        var time = "09:00";
        switch (reason)
        {
            case "past":
                date = new DateOnly(2026, 11, 20);
                break;
            case "too-far":
                date = new DateOnly(2027, 6, 1);
                break;
            case "blackout":
                await using (var lan = database.Lan())
                {
                    lan.BlackoutDates.Add(new BlackoutDate { Date = date, Reason = "closed" });
                    await lan.SaveChangesAsync();
                }

                break;
            case "off-grid":
                time = "09:07";
                break;
            case "closed-hours":
                time = "07:00";
                break;
            case "whole-home-not-at-opening":
                kind = BookingKinds.WholeHomeInstall;
                quoteKind = QuoteKinds.WholeHome;
                time = "10:00";
                break;
            case "whole-home-day-taken":
                kind = BookingKinds.WholeHomeInstall;
                quoteKind = QuoteKinds.WholeHome;
                time = "08:00";
                await Bookings.Existing(database, date, 15, 1);
                break;
            case "today-already-started":
                // The clock is 06:00 in Chicago on 2026-11-23: 05:00 today has begun (and is off the hours too, so it is "closed" or "past").
                date = new DateOnly(2026, 11, 23);
                time = "08:00";
                host.Time.Set(new DateTimeOffset(2026, 11, 23, 15, 0, 0, TimeSpan.Zero));
                break;
        }

        var quote = await Bookings.NewQuote(database, quoteKind);
        var key = NewKey();

        using var response = await Replay(Bookings.Body(quote, date, time, kind), key);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("NeedsReview", (await FormsHost.Json(response)).GetProperty("status").GetString());
        var appointment = Assert.Single(await AppointmentsOf(quote));
        Assert.Equal(AppointmentStatus.NeedsReview, appointment.Status);
        Assert.Equal(BusinessTime.ToInstant(date, TimeOnly.Parse(time)), appointment.StartsAt);
        Assert.Empty(await Refusals(key: key));
    }

    [DbTheory]
    [InlineData("unknown-quote", 404)]
    [InlineData("wrong-email", 404)]
    [InlineData("rejected-quote", 409)]
    [InlineData("quote-already-booked", 409)]
    [InlineData("kind-needs-another-quote", 400)]
    [InlineData("validation", 400)]
    [InlineData("cooldown", 429)]
    public async Task Every_other_refusal_is_answered_as_before_saves_no_appointment_and_is_kept(string reason, int status)
    {
        var date = Bookings.NextDay(database);
        var quote = await Bookings.NewQuote(database);
        var body = Bookings.Body(quote, date);
        switch (reason)
        {
            case "unknown-quote":
                body["quoteNumber"] = "00000001";
                break;
            case "wrong-email":
                body["email"] = Forms.NewEmail();
                break;
            case "rejected-quote":
                quote = await Bookings.NewQuote(database, status: QuoteStatus.Rejected);
                body = Bookings.Body(quote, date);
                break;
            case "quote-already-booked":
                using (var first = await host.Post(Bookings.Path, Bookings.Body(quote, Bookings.NextDay(database))))
                {
                    Assert.Equal(HttpStatusCode.Created, first.StatusCode);
                }

                break;
            case "kind-needs-another-quote":
                body["kind"] = BookingKinds.WholeHomeInstall;
                body["time"] = "08:00";
                break;
            case "validation":
                body["quoteNumber"] = "12";
                break;
            case "cooldown":
                var other = await Bookings.NewQuote(database, email: quote.Email);
                using (var first = await host.Post(Bookings.Path, Bookings.Body(other, Bookings.NextDay(database))))
                {
                    Assert.Equal(HttpStatusCode.Created, first.StatusCode);
                }

                break;
        }

        var key = NewKey();

        using var response = await Replay(body, key);

        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Equal(["true"], FormsHost.KeptValues(response));
        var row = Assert.Single(await Refusals(key: key));
        Assert.Equal("booking", row.Kind);
        Assert.Equal(status, row.Status);
        Assert.Equal(DateTimeOffset.Parse(ReceivedAt, null, System.Globalization.DateTimeStyles.AssumeUniversal), row.ReceivedAt);
        Assert.Equal(host.Time.GetUtcNow(), row.RefusedAt);
        Assert.NotNull(row.Body);
        Assert.Equal((string?)body["email"], row.Email);
        Assert.Equal(reason == "quote-already-booked" ? 1 : 0, (await AppointmentsOf(quote)).Count);
        await using var core = database.Core();
        Assert.False(await core.EdgeReceipts.AnyAsync(r => r.IdempotencyKey == key));
    }

    [DbFact]
    public async Task A_refused_booking_replay_sent_again_is_one_row_and_the_same_answer()
    {
        var body = Bookings.Body(await Bookings.NewQuote(database), Bookings.NextDay(database));
        body["quoteNumber"] = "00000001";
        var key = NewKey();

        using var first = await Replay(body, key);
        using var second = await Replay(body, key);

        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(["true"], FormsHost.KeptValues(first));
        Assert.Equal(["true"], FormsHost.KeptValues(second));
        Assert.Single(await Refusals(key: key));
    }

    [DbFact]
    public async Task A_key_used_for_a_different_booking_is_a_422_that_is_kept()
    {
        var key = NewKey();
        var first = await Bookings.NewQuote(database);
        var second = await Bookings.NewQuote(database);
        using var booked = await Replay(Bookings.Body(first, Bookings.NextDay(database)), key);

        using var other = await Replay(Bookings.Body(second, Bookings.NextDay(database)), key);

        await FormsHost.AssertProblem(other, (HttpStatusCode)422);
        Assert.Equal(["true"], FormsHost.KeptValues(other));
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        Assert.Empty(FormsHost.KeptValues(booked));
        Assert.Equal(422, Assert.Single(await Refusals(key: key)).Status);
    }

    [DbFact]
    public async Task If_the_refusal_cannot_be_written_the_answer_is_a_500_and_does_not_say_it_was_kept()
    {
        await using var own = await OwnDatabase.Create();
        using var ownHost = new FormsHost(own.Database);
        await using (var connection = await own.Database.OpenAsync())
        await using (var command = new Npgsql.NpgsqlCommand("DROP TABLE lan.offline_refusals", connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        var body = Bookings.Body(await Bookings.NewQuote(own.Database), Bookings.NextDay(own.Database));
        body["quoteNumber"] = "00000001";

        using var response = await ownHost.Post(
            Bookings.Path,
            body,
            configure: request =>
            {
                request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                request.Headers.TryAddWithoutValidation("Idempotency-Key", NewKey());
            });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(FormsHost.KeptValues(response));
    }

    [DbFact]
    public async Task Nothing_is_kept_for_a_booking_that_is_not_a_replay()
    {
        await using var lan = database.Lan();
        var before = await lan.OfflineRefusals.CountAsync();
        var body = Bookings.Body(await Bookings.NewQuote(database), Bookings.NextDay(database));
        body["quoteNumber"] = "00000001";

        using var plain = await host.Post(Bookings.Path, body);
        using var keyed = await host.Post(Bookings.Path, body, configure: r => r.Headers.TryAddWithoutValidation("Idempotency-Key", NewKey()));
        using var notTrusted = await Replay(body, NewKey(), receivedAt: "2026-11-23T12:05:01Z");

        Assert.Equal(HttpStatusCode.NotFound, plain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, keyed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notTrusted.StatusCode);
        Assert.Empty(FormsHost.KeptValues(plain));
        Assert.Empty(FormsHost.KeptValues(keyed));
        Assert.Empty(FormsHost.KeptValues(notTrusted));
        Assert.Equal(before, await lan.OfflineRefusals.CountAsync());
    }

    [DbFact]
    public async Task A_taken_time_is_still_a_409_when_the_replay_header_is_not_trusted()
    {
        var date = Bookings.NextDay(database);
        await Bookings.Existing(database, date, 9, 2);
        var quote = await Bookings.NewQuote(database);

        using var response = await Replay(Bookings.Body(quote, date, "09:00"), NewKey(), receivedAt: "2026-11-23T12:06:00Z");

        await FormsHost.AssertProblem(response, HttpStatusCode.Conflict);
        Assert.Empty(FormsHost.KeptValues(response));
        Assert.Empty(await AppointmentsOf(quote));
    }

    [DbFact]
    public async Task A_needs_review_booking_holds_no_time_so_the_slot_stays_open_and_the_quote_can_be_booked_again()
    {
        var date = Bookings.NextDay(database, 2);
        var held = await Bookings.Existing(database, date, 9, 2);
        var quote = await Bookings.NewQuote(database);
        using var review = await Replay(Bookings.Body(quote, date, "09:00"), NewKey());
        Assert.Equal("NeedsReview", (await FormsHost.Json(review)).GetProperty("status").GetString());
        await Bookings.SetStatus(database, held, AppointmentStatus.Cancelled);

        // The review row is not in the way of the time it asked for, nor of the quote's own booking.
        var other = await Bookings.NewQuote(database);
        using var taken = await host.Post(Bookings.Path, Bookings.Body(other, date, "09:00"));
        host.Time.Advance(TimeSpan.FromHours(25));
        using var again = await host.Post(Bookings.Path, Bookings.Body(quote, date.AddDays(1), "09:00"));

        Assert.Equal(HttpStatusCode.Created, taken.StatusCode);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [DbFact]
    public async Task Two_replays_for_one_time_in_parallel_make_one_scheduled_and_one_needs_review()
    {
        for (var round = 0; round < 4; round++)
        {
            var date = Bookings.NextDay(database);
            var first = await Bookings.NewQuote(database);
            var second = await Bookings.NewQuote(database);

            var responses = await Task.WhenAll(
                Replay(Bookings.Body(first, date, "09:00"), NewKey()),
                Replay(Bookings.Body(second, date, "09:00"), NewKey()));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            var statuses = new List<string?>();
            foreach (var response in responses)
            {
                statuses.Add((await FormsHost.Json(response)).GetProperty("status").GetString());
                response.Dispose();
            }

            Assert.Equal(["NeedsReview", "Scheduled"], statuses.Order().ToList());
            var all = (await AppointmentsOf(first)).Concat(await AppointmentsOf(second)).ToList();
            Assert.Equal(2, all.Count);
            Assert.Equal(1, all.Count(a => AppointmentStatuses.IsBlocking(a.Status)));
        }
    }

    [DbFact]
    public async Task Parallel_replays_with_one_key_make_one_appointment_and_one_set_of_emails()
    {
        var date = Bookings.NextDay(database);
        await Bookings.Existing(database, date, 9, 2);
        var quote = await Bookings.NewQuote(database);
        var key = NewKey();
        var body = Bookings.Body(quote, date, "09:00");

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Replay(body, key)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Single(await AppointmentsOf(quote));
        Assert.Equal(["booking-review", "booking-review-admin"], await Templates(quote));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // 18:00 for twelve hours runs to 06:00 the next day: different Chicago dates, so different day locks, and only the overlap check
    // and then the database's exclusion constraint stand between the two bookings. A replay that loses either one is a NeedsReview.
    [DbFact]
    public async Task Replays_that_overlap_across_midnight_in_parallel_make_one_scheduled_and_one_needs_review()
    {
        await using var owned = await OwnDatabase.Create();
        var own = owned.Database;
        await using (var lan = own.Lan())
        {
            await lan.AvailabilityRules.ExecuteDeleteAsync();
            for (short day = 0; day <= 6; day++)
            {
                lan.AvailabilityRules.Add(new AvailabilityRule { DayOfWeek = day, Opens = new TimeOnly(4, 0), Closes = new TimeOnly(18, 0), SlotMinutes = 60 });
            }

            await lan.SaveChangesAsync();
        }

        using var ownHost = new FormsHost(own);
        for (var round = 0; round < 8; round++)
        {
            var date = new DateOnly(2026, 11, 24).AddDays(round * 2);
            var evening = await Bookings.NewQuote(own);
            var earlyNextDay = await Bookings.NewQuote(own);

            Task<HttpResponseMessage> Send(JsonNode body) => ownHost.Post(
                Bookings.Path,
                body,
                configure: request =>
                {
                    request.Headers.TryAddWithoutValidation(EdgeOptions.ReplayHeader, ReceivedAt);
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", NewKey());
                });

            var responses = await Task.WhenAll(
                Send(Bookings.Body(evening, date, "18:00", BookingKinds.DropsOnlyInstall).With("durationMinutes", 720)),
                Send(Bookings.Body(earlyNextDay, date.AddDays(1), "04:00")));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            await using var read = own.Lan();
            var rows = await read.Appointments.Where(a => a.QuoteId == evening.QuoteId || a.QuoteId == earlyNextDay.QuoteId).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(1, rows.Count(a => a.Status == AppointmentStatus.Scheduled));
            Assert.Equal(1, rows.Count(a => a.Status == AppointmentStatus.NeedsReview));
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    // The edge checks a booking against its own snapshot before it takes it in, but the API trusts nothing about the date: a replay for a
    // date at either end of the calendar is answered, and never a 500 (which the edge would send again for ever).
    [DbTheory]
    [InlineData(9999, 12, 30, "09:00", BookingKinds.Survey, QuoteKinds.DropsOnly)]
    [InlineData(9999, 12, 31, "08:00", BookingKinds.Survey, QuoteKinds.DropsOnly)]
    [InlineData(9999, 12, 31, "08:00", BookingKinds.WholeHomeInstall, QuoteKinds.WholeHome)]
    [InlineData(9999, 12, 31, "09:00", BookingKinds.WholeHomeInstall, QuoteKinds.WholeHome)]
    [InlineData(1, 1, 1, "00:00", BookingKinds.Survey, QuoteKinds.DropsOnly)]
    [InlineData(1, 1, 2, "09:00", BookingKinds.Survey, QuoteKinds.DropsOnly)]
    [InlineData(2000, 1, 1, "09:00", BookingKinds.Survey, QuoteKinds.DropsOnly)]
    public async Task A_date_at_the_end_of_the_calendar_is_answered_never_a_server_error(int year, int month, int day, string time, string kind, string quoteKind)
    {
        var quote = await Bookings.NewQuote(database, quoteKind);
        var key = NewKey();

        using var response = await Replay(Bookings.Body(quote, new DateOnly(year, month, day), time, kind), key);

        Assert.True(
            response.StatusCode is HttpStatusCode.Created or HttpStatusCode.BadRequest,
            $"got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            // Refused, so kept for an admin.
            Assert.Single(await Refusals(key: key));
        }
        else
        {
            Assert.Equal("NeedsReview", (await FormsHost.Json(response)).GetProperty("status").GetString());
        }
    }

    [DbFact]
    public async Task A_replay_that_is_refused_keeps_its_row_in_the_site_it_was_for_only()
    {
        var body = Bookings.Body(await Bookings.NewQuote(database), Bookings.NextDay(database));
        body["quoteNumber"] = "00000001";
        var key = NewKey();

        using var response = await Replay(body, key);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var car = database.Car();
        Assert.False(await car.OfflineRefusals.AnyAsync(r => r.IdempotencyKey == key));
        Assert.Single(await Refusals(key: key));
    }

    [DbFact]
    public async Task A_car_consultation_booking_replay_is_a_needs_review_in_the_car_schema()
    {
        const string path = "/api/car/appointments";
        var email = Forms.NewEmail().ToLowerInvariant();
        Quoted quote;
        await using (var car = database.Car())
        {
            var customer = new Customer { Name = "Jane O'Neil", Email = email, Phone = "(555) 000-0000" };
            var row = new Quote { QuoteNumber = UniqueNumber(), CustomerId = customer.Id, Status = QuoteStatus.Pending, Kind = QuoteKinds.CarInstall };
            car.Customers.Add(customer);
            car.Quotes.Add(row);
            await car.SaveChangesAsync();
            quote = new Quoted(row.QuoteNumber, email, row.Id, customer.Id);
        }

        // 07:00 is before car's opening time (08:00): a time refusal.
        using var response = await Replay(Bookings.Body(quote, new DateOnly(2026, 11, 24), "07:00", BookingKinds.CarConsult), NewKey(), path: path);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("NeedsReview", (await FormsHost.Json(response)).GetProperty("status").GetString());
        await using var read = database.Car();
        var appointment = await read.Appointments.SingleAsync(a => a.QuoteId == quote.QuoteId);
        Assert.Equal(AppointmentStatus.NeedsReview, appointment.Status);
        await using var lan = database.Lan();
        Assert.False(await lan.Appointments.AnyAsync(a => a.CustomerId == quote.CustomerId));
    }

    private static string UniqueNumber() => ActionJackson.Data.UniqueNumber.RandomEightDigits();
}
