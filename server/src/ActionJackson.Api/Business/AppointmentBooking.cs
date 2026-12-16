using System.Globalization;
using System.Text.Json;
using ActionJackson.Api.Email;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Business;

// Availability and appointment booking of a business site. Everything the client sends (the query, the
// body, the Idempotency-Key header) is untrusted: it is checked by the Core validator and the Core rules
// (BookingRules, the one implementation of "is this start open", shared by both endpoints) before anything
// is written.
//
// A booking is one transaction across the site's schema and core (the email outbox and the receipt). It
// takes up to three advisory locks, always in this order: the email's (the same key as the quote and
// consultation forms), the Idempotency-Key's when there is one, and the Chicago start date's. The receipt is
// decided under the email and key locks, the quote, the one-per-quote and 24-hour rules under the email lock,
// and whether the time is open under all of them, so two requests for the same email, key or day take turns
// and the second sees the first one's rows. A drops-only install that runs past
// midnight also overlaps the next date's instants, which no day lock covers; the database's exclusion
// constraint is the last line there, and its error is answered like the check's.
//
// A booking the edge queued while the API was down and sends again (OfflineReplays: X-Edge-Replay, with the edge's key, and an
// Idempotency-Key) was told "received" at the edge, so a refusal for the time alone does not turn it away: the same checks decide, in
// the same order and under the same locks, and where they say no (outside the window, past, a blackout date, off the hours, a
// whole-home install not at opening, a clash, or the database's overlap constraint) the appointment is saved as NeedsReview at the
// requested start and end instead. NeedsReview holds no time (it is not a blocking status), and the admin and the customer are told it
// needs review. Every other refusal is answered as before.
internal sealed class AppointmentBooking(
    IServiceProvider services,
    CoreDbContext core,
    EmailOutboxWriter outbox,
    OfflineReplays replays,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    // Quote statuses a customer may still book against.
    private static readonly QuoteStatus[] Bookable = [QuoteStatus.Pending, QuoteStatus.Reviewed, QuoteStatus.Approved];

    public async Task<IResult> AvailabilityAsync(Site site, HttpRequest request, CancellationToken cancellationToken)
    {
        var options = SiteOptions.BookingFor(site);
        var now = clock.GetUtcNow();

        // The query rules and the answer are Core's (Availability), the same code the edge answers from when the API is down.
        var parsed = Availability.Parse(name => request.Query[name].ToArray(), BusinessTime.LocalDate(now), options);
        if (parsed.Query is not { } query)
        {
            return PublicForms.Invalid(parsed.Errors);
        }

        if (query.IsEmpty)
        {
            return TypedResults.Ok(new AvailabilityResponse(BusinessTime.ZoneId, []));
        }

        var db = SiteDbContexts.For(services, site);
        var rules = await BookingData.LoadRulesAsync(db, query.First, query.Last, now, options.Limits.DaysAhead, cancellationToken);
        return TypedResults.Ok(Availability.Answer(rules, query));
    }

    public Task<IResult> CreateAsync(Site site, HttpContext http, CancellationToken cancellationToken) =>
        replays.RunAsync(
            site,
            OfflineRefusalKinds.Booking,
            http,
            keyRequired: true,
            (key, body, token) => CreateAsync(site, http, key, body, token),
            cancellationToken);

    private async Task<IResult> CreateAsync(Site site, HttpContext http, string? key, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        var endpoint = $"POST /api/{site.Schema()}/appointments";
        var hash = key is null ? string.Empty : Idempotency.Hash(endpoint, body.Span);

        // A retry gets the first answer before anything is checked, so the rules below (the 24 hours, the
        // quote that already has an appointment) cannot turn a replay into an error.
        if (key is not null && await Idempotency.FindAsync(core, key, cancellationToken) is { } stored)
        {
            return Idempotency.Answer(stored, site, endpoint, hash, http.Response);
        }

        var (input, parseFailure) = JsonBody.Parse<BookingInput>(body);
        if (parseFailure is not null)
        {
            return parseFailure;
        }

        var options = SiteOptions.BookingFor(site);
        var validation = BookingValidator.Validate(input, options);
        PublicForms.CheckRecipient(validation.Errors, input?.Email, "email");
        if (!validation.Errors.IsValid)
        {
            return PublicForms.Invalid(validation.Errors);
        }

        var request = validation.Request!;
        var sourceIp = http.GetClientIp().ToString();
        var userAgent = PublicForms.UserAgentOf(http);
        var replayAt = http.GetReplayReceivedAt();
        var db = SiteDbContexts.For(services, site);

        // Set when the database's overlap constraint refused a replay at the insert: it is decided again, as a NeedsReview.
        var forceReview = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await BusinessTransaction.ExecuteAsync<IResult>(
                    db,
                    core,
                    token => BookAsync(db, site, options, request, key, endpoint, hash, sourceIp, userAgent, replayAt, forceReview, http.Response, token),
                    cancellationToken);
            }
            catch (Exception e) when (attempt < BookingData.MaxAttempts && BookingData.IsDeadlock(e))
            {
                // Two bookings that overlap in time but not by date wait for each other's insert, and the
                // database ends the deadlock by cancelling one. That one rolled back whole: decide it again,
                // under the locks, now that the other has committed (and is a conflict, or is gone).
            }
            catch (DbUpdateException e) when (key is not null && Idempotency.IsReceiptKeyViolation(e))
            {
                // Another request with this key committed its receipt first. Ours rolled back with
                // everything it wrote, so the winner's receipt decides: its answer, or a 422 when the
                // requests differ.
                db.ChangeTracker.Clear();
                core.ChangeTracker.Clear();
                var winner = await Idempotency.FindAsync(core, key, cancellationToken);
                if (winner is null)
                {
                    throw;
                }

                return Idempotency.Answer(winner, site, endpoint, hash, http.Response);
            }
            catch (DbUpdateException e) when (replayAt is not null && !forceReview && BookingData.IsTimeTaken(e))
            {
                // The checks passed in two requests that no lock made take turns, and the database refused the second one's time. A
                // replay is not turned away for that: decide it again, as a NeedsReview (the first one's rows are committed and
                // this one's rolled back whole).
                forceReview = true;
            }
            catch (DbUpdateException e) when (BookingData.MapConstraintViolation(e) is { } conflict)
            {
                return conflict;
            }
        }
    }

    // Inside the transaction. Returns the answer; anything it returns other than the 201 has written nothing.
    private async Task<IResult> BookAsync(
        BusinessDbContext db,
        Site site,
        BookingForm options,
        BookingRequest request,
        string? key,
        string endpoint,
        string hash,
        string sourceIp,
        string userAgent,
        DateTimeOffset? replayAt,
        bool forceReview,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        // Entities from an earlier attempt must not leak in: the contexts are scoped to the request.
        db.ChangeTracker.Clear();
        core.ChangeTracker.Clear();

        await PublicForms.LockEmailAsync(db, site, request.Email, cancellationToken);
        if (key is not null)
        {
            // Requests that share a key but not an email take different email locks, so the key has a lock
            // of its own, second in the order (email, key, day): the second request waits for the first to
            // commit and then finds its receipt, instead of being decided on the rows the first one wrote.
            await Idempotency.LockKeyAsync(db, site, key, cancellationToken);
        }

        // The retry that waited for the locks finds the winner's receipt here.
        if (key is not null && await Idempotency.FindAsync(core, key, cancellationToken) is { } stored)
        {
            return Idempotency.Answer(stored, site, endpoint, hash, response);
        }

        // The quote's row is locked FOR SHARE before it is read (BookingData.LockQuoteAsync says why), and the lock is held to
        // the end of the booking: the status read below is the current one, and a rejection waits for this booking.
        await BookingData.LockQuoteAsync(db, site, request.QuoteNumber, cancellationToken);

        var now = clock.GetUtcNow();
        var quote = await db.Quotes
            .AsNoTracking()
            .Where(q => q.QuoteNumber == request.QuoteNumber)
            .Select(q => new { q.Id, q.Kind, q.Status, q.CustomerId, q.Details })
            .SingleOrDefaultAsync(cancellationToken);
        var customer = quote is null
            ? null
            : await db.Customers
                .AsNoTracking()
                .Where(c => c.Id == quote.CustomerId)
                .Select(c => new { c.Id, c.Name, c.Email })
                .SingleOrDefaultAsync(cancellationToken);

        // A missing quote and a wrong email are one answer: the endpoint cannot be used to find out which
        // numbers or emails exist.
        if (quote is null || customer is null || CustomerRules.NormalizeEmail(customer.Email) != request.Email)
        {
            return NoQuote();
        }

        var kindLabel = options.Kinds.LabelOf(request.Kind) ?? request.Kind;
        if (BookingKinds.QuoteKindFor(request.Kind) is { } needed && needed != quote.Kind)
        {
            var neededLabel = options.QuoteKinds.LabelOf(needed) ?? needed;
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["kind"] = [$"{kindLabel} needs a {neededLabel} quote."],
            });
        }

        if (!Bookable.Contains(quote.Status))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: "This quote can't be booked.");
        }

        // A car install's length is its quote's, never the client's (the validator refuses a durationMinutes for it). It is read here,
        // in this transaction with the rest of the booking's reads, so a change of the times applies to the next booking only.
        if (request.Kind == BookingKinds.CarInstall)
        {
            request = request with { Duration = await CarInstallDuration.ForQuoteAsync(db, quote.Details, cancellationToken) };
        }

        AppointmentStatus[] blocking = [.. AppointmentStatuses.Blocking];
        if (await db.Appointments.AnyAsync(a => a.QuoteId == quote.Id && blocking.Contains(a.Status), cancellationToken))
        {
            return BookingData.QuoteBooked();
        }

        var cutoff = now - TimeSpan.FromHours(24);
        var email = request.Email;
        if (await db.Appointments.AnyAsync(
            a => a.CreatedAt > cutoff && db.Customers.Any(c => c.Id == a.CustomerId && c.Email.ToLower() == email),
            cancellationToken))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                detail: "You already booked an appointment in the last 24 hours.");
        }

        // The time. An ordinary request is refused when it is not open; a replay is saved as a NeedsReview instead (replayAt is set), and
        // everything above this point (the quote, the one-per-quote rule, the 24 hours) was decided as for any request.
        var needsReview = replayAt is not null && forceReview;

        // The date is checked against the window before anything is built around it: the query window of
        // BookingData.LoadRulesAsync adds days on both sides, which a date at the end of the calendar cannot take.
        if (!needsReview && TimeRefusal(BookingRules.CheckWindow(request.Date, now, options.Limits.DaysAhead), options) is { } outside)
        {
            if (replayAt is null)
            {
                return outside;
            }

            needsReview = true;
        }

        if (!needsReview)
        {
            await BookingData.LockDayAsync(db, site, request.Date, cancellationToken);

            var rules = await BookingData.LoadRulesAsync(db, request.Date, request.Date, now, options.Limits.DaysAhead, cancellationToken);
            if (TimeRefusal(rules.Check(request.Date, request.Time, request.Kind, request.Duration), options) is { } refusal)
            {
                if (replayAt is null)
                {
                    return refusal;
                }

                needsReview = true;
            }
        }

        // A date so far out that its end does not fit the calendar cannot be saved even as a review.
        if (needsReview && request.StartsAt > DateTimeOffset.MaxValue - request.Duration - TimeSpan.FromDays(1))
        {
            return TimeRefusal(SlotCheck.TooFarAhead, options)!;
        }

        var status = needsReview ? AppointmentStatus.NeedsReview : AppointmentStatus.Scheduled;
        var appointment = new Appointment
        {
            CustomerId = customer.Id,
            QuoteId = quote.Id,
            Kind = request.Kind,
            StartsAt = request.StartsAt,
            EndsAt = request.EndsAt,
            Status = status,
            Notes = request.Notes,
            Details = DetailsJson.Serialize(new AppointmentDetails(request.Phone)),
            SourceIp = sourceIp,
            UserAgent = userAgent,
            CreatedAt = now,
            UpdatedAt = now,
        };
        appointment.History.Add(new AppointmentHistoryEntry
        {
            At = now,
            Actor = "customer",
            FromStatus = null,
            ToStatus = status,
            ToStartsAt = request.StartsAt,
        });
        db.Appointments.Add(appointment);

        var customerName = customer.Name;
        var appointmentText = $"{kindLabel} ({HoursText(request.Duration)})";
        if (needsReview)
        {
            outbox.Queue(core, request.Email, EmailTemplates.Render(new BookingReviewModel(
                site,
                request.QuoteNumber,
                customerName,
                request.StartsAt,
                request.Phone,
                request.Notes)));
            outbox.QueueAdmin(core, EmailTemplates.Render(new BookingReviewAdminModel(
                site,
                request.QuoteNumber,
                customerName,
                request.Email,
                request.Phone,
                request.StartsAt,
                request.Notes,
                appointmentText,
                sourceIp,
                replayAt!.Value)));
        }
        else
        {
            outbox.Queue(core, request.Email, EmailTemplates.Render(new BookingConfirmationModel(
                site,
                request.QuoteNumber,
                customerName,
                request.StartsAt,
                request.Phone,
                request.Notes)));
            outbox.QueueAdmin(core, EmailTemplates.Render(new BookingAdminModel(
                site,
                request.QuoteNumber,
                customerName,
                request.Email,
                request.Phone,
                request.StartsAt,
                request.Notes,
                appointmentText,
                sourceIp)));
        }

        // A replay's answer says which it was; an ordinary booking's answer is what it always was.
        var booked = new AppointmentBooked(
            request.QuoteNumber,
            request.Kind,
            BusinessTime.ToLocal(request.StartsAt),
            BusinessTime.ToLocal(request.EndsAt),
            replayAt is null ? null : status.ToString());
        var json = JsonSerializer.Serialize(booked, ResponseJson);
        if (key is not null)
        {
            core.EdgeReceipts.Add(new EdgeReceipt
            {
                IdempotencyKey = key,
                Site = site,
                Endpoint = endpoint,
                RequestHash = hash,
                ResponseStatus = StatusCodes.Status201Created,
                ResponseBody = json,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);

        return Results.Text(json, "application/json", System.Text.Encoding.UTF8, StatusCodes.Status201Created);
    }

    // The refusal a start's check gives (null for an open one): the one place the sentences of "that time is not open" live.
    private static IResult? TimeRefusal(SlotCheck check, BookingForm options) => check switch
    {
        SlotCheck.Open => null,
        SlotCheck.Past => Invalid("date", "Choose a date and time that are still ahead."),
        SlotCheck.TooFarAhead => Invalid("date", $"Appointments can be booked up to {options.Limits.DaysAhead} days ahead."),
        SlotCheck.Blackout => Invalid("date", "We have no appointments on that date."),
        SlotCheck.Closed => Invalid("time", "We have no appointments at that time."),
        SlotCheck.Conflict => BookingData.TimeTaken(),
        _ => throw new ArgumentOutOfRangeException(nameof(check), check, "unknown slot check"),
    };

    // POST /api/car/appointments/length: how long the car install of a quote would take, for the booking page to ask for open times.
    // The quote is found as a booking finds it (its number and the customer's email), and every other case is the one 404 sentence
    // the booking gives, so the answer cannot tell an existing quote from a missing one, another customer's, a consultation's or a
    // closed one. A POST, so the email never goes in an address. It writes nothing; the booking reads the length again.
    public async Task<IResult> LengthAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var (body, bodyFailure) = await JsonBody.ReadBytesAsync(http.Request, cancellationToken);
        if (bodyFailure is not null)
        {
            return bodyFailure;
        }

        var (input, parseFailure) = JsonBody.Parse<CarInstallLengthInput>(body);
        if (parseFailure is not null)
        {
            return parseFailure;
        }

        var validation = CarInstallLengthValidator.Validate(input);
        if (!validation.Errors.IsValid)
        {
            return PublicForms.Invalid(validation.Errors);
        }

        var request = validation.Request!;
        var db = SiteDbContexts.For(services, Site.Car);
        http.Response.Headers.CacheControl = "no-store";
        return await ReadSnapshot.ExecuteAsync(
            db,
            async token =>
            {
                var quote = await db.Quotes
                    .AsNoTracking()
                    .Where(q => q.QuoteNumber == request.QuoteNumber)
                    .Select(q => new { q.Kind, q.Status, q.CustomerId, q.Details })
                    .SingleOrDefaultAsync(token);
                var email = quote is null
                    ? null
                    : await db.Customers.AsNoTracking().Where(c => c.Id == quote.CustomerId).Select(c => c.Email).SingleOrDefaultAsync(token);
                if (quote is null
                    || email is null
                    || CustomerRules.NormalizeEmail(email) != request.Email
                    || quote.Kind != QuoteKinds.CarInstall
                    || !Bookable.Contains(quote.Status))
                {
                    return NoQuote();
                }

                var length = await CarInstallDuration.ForQuoteAsync(db, quote.Details, token);
                return Results.Ok(new CarInstallLengthResponse((int)length.TotalMinutes));
            },
            cancellationToken);
    }

    // The one answer for a quote that cannot be booked by this number and email, whatever the reason.
    private static IResult NoQuote() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: "No quote matches that number and email.");

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    // "2 hours", "1 hour": the lengths are whole hours.
    private static string HoursText(TimeSpan duration)
    {
        var hours = (int)duration.TotalHours;
        return hours == 1 ? "1 hour" : $"{hours.ToString(CultureInfo.InvariantCulture)} hours";
    }
}
