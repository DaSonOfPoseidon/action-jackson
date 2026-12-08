using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The admin's appointment endpoints. The tests of a class share one database, and two appointments that hold
// their time cannot overlap in it, so every test uses days of its own: far days (2028, outside the booking window) for
// rows only read or changed in status, and Bookings.NextDay (inside the window) for a time an admin may move to.
public class AppointmentAdminTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string List = "/api/admin/appointments";

    // The updatedAt of every seeded appointment: before the host's clock (2026-11-23 12:00 UTC).
    private static readonly DateTimeOffset Version = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static int nextFarDay;

    private readonly AdminHost host = new(database);

    public void Dispose() => host.Dispose();

    // A Chicago date nothing else in the run has used, far outside the booking window.
    private static DateOnly FarDay() => new DateOnly(2028, 1, 1).AddDays(Interlocked.Increment(ref nextFarDay));

    private static string Token() => $"zz{Guid.NewGuid():N}"[..14];

    private static string Path(string site, Guid id) => $"/api/admin/{site}/appointments/{id}";

    private static string Text(DateOnly date) => Bookings.Text(date);

    private async Task<(AdminSession Session, string Email)> SignedIn()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (session, user.Email!);
    }

    private BusinessDbContext Open(Site site) => site == Site.Lan ? database.Lan() : database.Car();

    private sealed record Seeded(Guid Id, Guid CustomerId, Guid? QuoteId, string? QuoteNumber, string Name, string Email);

    private async Task<Seeded> Seed(
        Site site,
        DateOnly date,
        int hour = 9,
        int hours = 2,
        AppointmentStatus status = AppointmentStatus.Scheduled,
        string kind = BookingKinds.Survey,
        string? name = null,
        string? notes = null,
        bool withQuote = false,
        Guid? quoteId = null,
        string? phone = "(555) 123-4567",
        string? detailsPhone = null,
        bool address = false)
    {
        await using var db = Open(site);
        var customer = new Customer
        {
            Name = name ?? $"{Token()} Jane",
            Email = $"{Guid.NewGuid():N}@example.com",
            Phone = phone,
            AddressLine1 = address ? "12 Elm Street" : null,
            City = address ? "Austin" : null,
            State = address ? "TX" : null,
            PostalCode = address ? "78701" : null,
        };
        db.Customers.Add(customer);
        string? quoteNumber = null;
        if (withQuote)
        {
            var quote = new Quote
            {
                QuoteNumber = UniqueNumber.RandomEightDigits(),
                CustomerId = customer.Id,
                Status = QuoteStatus.Approved,
                Kind = QuoteKinds.DropsOnly,
            };
            db.Quotes.Add(quote);
            quoteId = quote.Id;
            quoteNumber = quote.QuoteNumber;
        }
        else if (quoteId is { } known)
        {
            quoteNumber = await db.Quotes.Where(q => q.Id == known).Select(q => q.QuoteNumber).SingleAsync();
        }

        var start = BusinessTime.ToInstant(date, new TimeOnly(hour, 0));
        var appointment = new Appointment
        {
            CustomerId = customer.Id,
            QuoteId = quoteId,
            Kind = kind,
            StartsAt = start,
            EndsAt = start.AddHours(hours),
            Status = status,
            Notes = notes,
            Details = detailsPhone is null ? "{}" : $$"""{"phone":"{{detailsPhone}}"}""",
            CreatedAt = Version,
            UpdatedAt = Version,
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return new Seeded(appointment.Id, customer.Id, quoteId, quoteNumber, customer.Name, customer.Email);
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await AdminSession.Json(response);
    }

    private Task<HttpResponseMessage> Patch(AdminSession session, string site, Guid id, JsonNode? body, bool withToken = true) =>
        session.Send(HttpMethod.Patch, Path(site, id), body, withToken);

    // The body of a save. `version` is the updatedAt the admin saw: the seeded rows' unless the test says another.
    private static JsonObject Change(
        string expected,
        string? status = null,
        string? notes = null,
        string? date = null,
        string? time = null,
        DateTimeOffset? version = null)
    {
        var body = new JsonObject { ["expectedStatus"] = expected, ["expectedUpdatedAt"] = (version ?? Version).ToString("O") };
        if (status is not null)
        {
            body["status"] = status;
        }

        if (notes is not null)
        {
            body["notes"] = notes;
        }

        if (date is not null)
        {
            body["date"] = date;
        }

        if (time is not null)
        {
            body["time"] = time;
        }

        return body;
    }

    private async Task<Appointment> Stored(Site site, Guid id)
    {
        await using var db = Open(site);
        return await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    private async Task<List<AppointmentHistoryEntry>> HistoryOf(Site site, Guid id)
    {
        await using var db = Open(site);
        return await db.AppointmentHistory.AsNoTracking().Where(h => h.AppointmentId == id).OrderBy(h => h.At).ThenBy(h => h.Id).ToListAsync();
    }

    private async Task<List<AuditLogEntry>> AuditFor(Guid id)
    {
        await using var core = database.Core();
        return await core.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == "appointment" && row.EntityId == id.ToString())
            .OrderBy(row => row.Id)
            .ToListAsync();
    }

    private static async Task<string> Detail(HttpResponseMessage response) =>
        (await FormsHost.AssertProblem(response, HttpStatusCode.Conflict)).GetProperty("detail").GetString()!;

    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_endpoint_is_a_401()
    {
        var session = host.NewSession();
        var id = Guid.NewGuid();

        using var list = await session.Get($"{List}?from=2028-01-01&to=2028-01-07");
        using var get = await session.Get(Path("lan", id));
        using var starts = await session.Get($"{Path("lan", id)}/availability?date=2028-01-01");
        using var patch = await Patch(session, "lan", id, Change("Scheduled", "Confirmed"), withToken: false);

        await FormsHost.AssertProblem(list, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(get, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(starts, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(patch, HttpStatusCode.Unauthorized);
    }

    [DbFact]
    public async Task A_patch_without_the_antiforgery_token_is_a_400_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", "Confirmed"), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, row.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, row.Id));
    }

    // ---- the list ----

    private async Task<JsonElement> ListOf(AdminSession session, string query)
    {
        using var response = await session.Get($"{List}?{query}");
        return await Body(response);
    }

    private static Guid[] Ids(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    [DbFact]
    public async Task The_list_merges_both_sites_soonest_first_and_tags_each_row()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();
        var late = await Seed(Site.Lan, day, hour: 14, name: $"{token} late", withQuote: true);
        var early = await Seed(Site.Car, day, hour: 9, name: $"{token} early");
        var middle = await Seed(Site.Lan, day, hour: 11, name: $"{token} middle");

        var list = await ListOf(session, $"q={token}&from={Text(day)}&to={Text(day)}");

        Assert.Equal([early.Id, middle.Id, late.Id], Ids(list));
        Assert.False(list.GetProperty("truncated").GetBoolean());
        var items = list.GetProperty("items");
        Assert.Equal(["car", "lan", "lan"], items.EnumerateArray().Select(item => item.GetProperty("site").GetString()));
        var last = items[2];
        Assert.Equal("survey", last.GetProperty("kind").GetString());
        Assert.Equal("Scheduled", last.GetProperty("status").GetString());
        Assert.Equal($"{token} late", last.GetProperty("customerName").GetString());
        Assert.Equal(late.Email, last.GetProperty("customerEmail").GetString());
        Assert.Equal(late.QuoteNumber, last.GetProperty("quoteNumber").GetString());
        Assert.Equal(BusinessTime.ToInstant(day, new TimeOnly(14, 0)), last.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("quoteNumber").ValueKind);
        Assert.False(last.TryGetProperty("notes", out _), "the list never carries the notes");
    }

    [DbFact]
    public async Task The_range_is_whole_chicago_days_and_both_ends_are_included()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();
        FarDay();
        FarDay();

        // 23:30 on the day is the next UTC day; 00:00 is the first minute of its Chicago day.
        var evening = await Seed(Site.Lan, day, hour: 22, hours: 1, name: $"{token} evening");
        var midnight = await Seed(Site.Car, day.AddDays(1), hour: 0, hours: 1, name: $"{token} midnight");
        var before = await Seed(Site.Lan, day.AddDays(-1), hour: 23, hours: 1, name: $"{token} before");
        var after = await Seed(Site.Lan, day.AddDays(2), hour: 0, hours: 1, name: $"{token} after");

        var first = await ListOf(session, $"q={token}&from={Text(day)}&to={Text(day)}");
        var both = await ListOf(session, $"q={token}&from={Text(day)}&to={Text(day.AddDays(1))}");
        var wide = await ListOf(session, $"q={token}&from={Text(day.AddDays(-1))}&to={Text(day.AddDays(2))}");

        Assert.Equal([evening.Id], Ids(first));
        Assert.Equal([evening.Id, midnight.Id], Ids(both));
        Assert.Equal([before.Id, evening.Id, midnight.Id, after.Id], Ids(wide));
    }

    [DbFact]
    public async Task The_site_and_status_filters_keep_only_what_they_name()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();
        var lan = await Seed(Site.Lan, day, hour: 8, name: $"{token} a");
        var car = await Seed(Site.Car, day, hour: 8, name: $"{token} b", status: AppointmentStatus.NoShow);
        var cancelled = await Seed(Site.Lan, day, hour: 12, name: $"{token} c", status: AppointmentStatus.Cancelled);
        var range = $"q={token}&from={Text(day)}&to={Text(day)}";

        Assert.Equal([lan.Id, cancelled.Id], Ids(await ListOf(session, $"{range}&site=lan")));
        Assert.Equal([car.Id], Ids(await ListOf(session, $"{range}&site=car")));
        Assert.Equal([car.Id], Ids(await ListOf(session, $"{range}&status=NoShow")));
        Assert.Equal([cancelled.Id], Ids(await ListOf(session, $"{range}&status=Cancelled&site=lan")));
        Assert.Empty(Ids(await ListOf(session, $"{range}&status=Completed")));
    }

    [DbFact]
    public async Task The_search_matches_name_email_phone_and_quote_number_in_any_case()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();
        var byName = await Seed(Site.Lan, day, hour: 8, name: $"{token} Jane Doe");
        var byPhone = await Seed(Site.Lan, day, hour: 11, phone: $"(555) {token[2..8]}");
        var byQuote = await Seed(Site.Car, day, hour: 8, withQuote: true);
        var range = $"from={Text(day)}&to={Text(day)}";

        Assert.Equal([byName.Id], Ids(await ListOf(session, $"{range}&q={token.ToUpperInvariant()}+jane")));
        Assert.Equal([byPhone.Id], Ids(await ListOf(session, $"{range}&q={Uri.EscapeDataString($"(555) {token[2..8]}")}")));
        Assert.Equal([byQuote.Id], Ids(await ListOf(session, $"{range}&q={byQuote.QuoteNumber}")));
        Assert.Equal([byQuote.Id], Ids(await ListOf(session, $"{range}&q={byQuote.Email.ToUpperInvariant()}")));
    }

    [DbFact]
    public async Task Wildcards_in_the_search_match_only_themselves()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();
        var percent = await Seed(Site.Lan, day, hour: 8, name: $"{token} 100% sure");
        await Seed(Site.Lan, day, hour: 11, name: $"{token} 100 sure");
        var underscore = await Seed(Site.Car, day, hour: 8, name: $"{token} a_b");
        await Seed(Site.Car, day, hour: 11, name: $"{token} axb");
        var range = $"from={Text(day)}&to={Text(day)}";

        Assert.Equal([percent.Id], Ids(await ListOf(session, $"{range}&q={token}+100%25")));
        Assert.Equal([underscore.Id], Ids(await ListOf(session, $"{range}&q={token}+a_b")));
        Assert.Empty(Ids(await ListOf(session, $"{range}&q=%25%25")));
    }

    [DbFact]
    public async Task A_list_of_more_than_1000_is_cut_at_1000_and_says_so()
    {
        var (session, _) = await SignedIn();
        var token = Token();
        var day = FarDay();

        // Cancelled appointments hold no time, so a thousand and one can share a day.
        await using (var db = database.Lan())
        {
            var customer = new Customer { Name = $"{token} Many", Email = $"{Guid.NewGuid():N}@example.com" };
            db.Customers.Add(customer);
            var start = BusinessTime.ToInstant(day, new TimeOnly(8, 0));
            for (var i = 0; i < 1001; i++)
            {
                db.Appointments.Add(new Appointment
                {
                    CustomerId = customer.Id,
                    Kind = BookingKinds.Survey,
                    StartsAt = start,
                    EndsAt = start.AddHours(1),
                    Status = AppointmentStatus.Cancelled,
                });
            }

            await db.SaveChangesAsync();
        }

        var list = await ListOf(session, $"q={token}&from={Text(day)}&to={Text(day)}");

        Assert.Equal(1000, list.GetProperty("items").GetArrayLength());
        Assert.True(list.GetProperty("truncated").GetBoolean());
    }

    [DbTheory]
    [InlineData("from=2028-01-01", "to")]
    [InlineData("to=2028-01-07", "from")]
    [InlineData("from=2028-01-07&to=2028-01-01", "to")]
    [InlineData("from=2028-01-01&to=2028-03-05", "to")]
    [InlineData("from=2028-1-1&to=2028-01-07", "from")]
    [InlineData("from=0001-01-01&to=0001-01-07", "from")]
    [InlineData("from=9999-12-25&to=9999-12-31", "from")]
    [InlineData("from=2028-01-01&from=2028-01-02&to=2028-01-07", "from")]
    [InlineData("from=2028-01-01&to=2028-01-07&site=main", "site")]
    [InlineData("from=2028-01-01&to=2028-01-07&site=lan&site=car", "site")]
    [InlineData("from=2028-01-01&to=2028-01-07&status=scheduled", "status")]
    [InlineData("from=2028-01-01&to=2028-01-07&status=1", "status")]
    [InlineData("from=2028-01-01&to=2028-01-07&q=a%00b", "q")]
    public async Task A_bad_query_parameter_is_a_400_naming_it(string query, string key)
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get($"{List}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        Assert.True(body.GetProperty("errors").TryGetProperty(key, out _), await response.Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task A_range_of_62_days_after_the_start_is_accepted()
    {
        var (session, _) = await SignedIn();

        using var response = await session.Get($"{List}?q={Token()}&from=2028-01-01&to=2028-03-03");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- the detail ----

    [DbFact]
    public async Task The_detail_has_the_customer_the_quote_the_history_and_the_allowed_moves()
    {
        var (session, _) = await SignedIn();
        var day = FarDay();
        var row = await Seed(Site.Lan, day, hour: 9, hours: 2, notes: "Gate code 1234", withQuote: true, address: true);
        await using (var db = database.Lan())
        {
            db.AppointmentHistory.Add(new AppointmentHistoryEntry
            {
                AppointmentId = row.Id,
                At = Version,
                Actor = "customer",
                ToStatus = AppointmentStatus.Scheduled,
                ToStartsAt = BusinessTime.ToInstant(day, new TimeOnly(9, 0)),
            });
            db.AppointmentHistory.Add(new AppointmentHistoryEntry
            {
                AppointmentId = row.Id,
                At = Version.AddHours(1),
                Actor = "someone@example.com",
                FromStatus = AppointmentStatus.Scheduled,
                ToStatus = AppointmentStatus.Confirmed,
            });
            await db.SaveChangesAsync();
        }

        using var response = await session.Get(Path("lan", row.Id));

        var body = await Body(response);
        Assert.Equal("lan", body.GetProperty("site").GetString());
        Assert.Equal(row.Id, body.GetProperty("id").GetGuid());
        Assert.Equal("survey", body.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("kindLabel").GetString()));
        Assert.NotEqual("survey", body.GetProperty("kindLabel").GetString());
        Assert.Equal("Scheduled", body.GetProperty("status").GetString());
        Assert.Equal("Gate code 1234", body.GetProperty("notes").GetString());
        Assert.Equal(row.QuoteNumber, body.GetProperty("quoteNumber").GetString());
        Assert.Equal(120, body.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(Version, body.GetProperty("updatedAt").GetDateTimeOffset());
        var customer = body.GetProperty("customer");
        Assert.Equal(row.Name, customer.GetProperty("name").GetString());
        Assert.Equal(row.Email, customer.GetProperty("email").GetString());
        Assert.Equal("(555) 123-4567", customer.GetProperty("phone").GetString());
        Assert.Equal(["12 Elm Street", "Austin, TX 78701"], customer.GetProperty("addressLines").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(
            AppointmentWorkflow.AllowedFrom(AppointmentStatus.Scheduled).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(
            ["Scheduled", "Confirmed", "NeedsReview"],
            body.GetProperty("rescheduleStatuses").EnumerateArray().Select(x => x.GetString()));

        // Newest first.
        var history = body.GetProperty("history");
        Assert.Equal(2, history.GetArrayLength());
        Assert.Equal("someone@example.com", history[0].GetProperty("actor").GetString());
        Assert.Equal("Confirmed", history[0].GetProperty("toStatus").GetString());
        Assert.Equal("customer", history[1].GetProperty("actor").GetString());
        Assert.Equal(JsonValueKind.Null, history[1].GetProperty("fromStatus").ValueKind);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [DbFact]
    public async Task The_phone_is_the_customers_or_else_the_one_given_when_booking()
    {
        var (session, _) = await SignedIn();
        var own = await Seed(Site.Lan, FarDay(), phone: "(555) 111-1111", detailsPhone: "(555) 222-2222");
        var booked = await Seed(Site.Lan, FarDay(), phone: null, detailsPhone: "(555) 222-2222");
        var none = await Seed(Site.Lan, FarDay(), phone: " ");

        Assert.Equal("(555) 111-1111", Phone(await Body(await session.Get(Path("lan", own.Id)))));
        Assert.Equal("(555) 222-2222", Phone(await Body(await session.Get(Path("lan", booked.Id)))));
        Assert.Equal(JsonValueKind.Null, (await Body(await session.Get(Path("lan", none.Id)))).GetProperty("customer").GetProperty("phone").ValueKind);

        static string? Phone(JsonElement body) => body.GetProperty("customer").GetProperty("phone").GetString();
    }

    [DbFact]
    public async Task A_car_detail_comes_from_the_car_schema_and_the_other_site_is_a_404()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, FarDay(), name: $"{Token()} Carl", kind: BookingKinds.CarInstall, withQuote: true);
        var unknown = await Seed(Site.Car, FarDay(), name: $"{Token()} Carl", kind: BookingKinds.Survey);

        using var car = await session.Get(Path("car", row.Id));
        using var lan = await session.Get(Path("lan", row.Id));
        using var other = await session.Get(Path("car", unknown.Id));

        var body = await Body(car);
        Assert.Equal("car", body.GetProperty("site").GetString());

        // The label is car's own contract's; a kind it does not list is shown as stored.
        Assert.Equal("Install", body.GetProperty("kindLabel").GetString());
        Assert.Equal(row.QuoteNumber, body.GetProperty("quoteNumber").GetString());
        Assert.Equal("survey", (await Body(other)).GetProperty("kindLabel").GetString());
        await FormsHost.AssertProblem(lan, HttpStatusCode.NotFound);
    }

    [DbTheory]
    [InlineData("main", "00000000-0000-0000-0000-000000000001")]
    [InlineData("dev", "00000000-0000-0000-0000-000000000001")]
    [InlineData("LAN", "00000000-0000-0000-0000-000000000001")]
    [InlineData("lan", "00000000-0000-0000-0000-000000000001")]
    [InlineData("lan", "not-a-guid")]
    [InlineData("lan", "0000000000000000000000000000000f")]
    [InlineData("lan", "%7B00000000-0000-0000-0000-000000000001%7D")]
    [InlineData("lan", "%2500000000-0000-0000-0000-00000000000%25")]
    public async Task An_unknown_site_a_malformed_id_or_a_missing_appointment_is_a_404(string site, string id)
    {
        var (session, _) = await SignedIn();
        var path = $"/api/admin/{site}/appointments/{id}";

        using var get = await session.Get(path);
        using var starts = await session.Get($"{path}/availability?date=2028-01-01");
        using var patch = await session.Send(HttpMethod.Patch, path, Change("Scheduled", "Confirmed"), withToken: true);

        await FormsHost.AssertProblem(get, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(starts, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(patch, HttpStatusCode.NotFound);
    }

    // ---- the open starts of a date ----

    private async Task<string[]> Starts(AdminSession session, Guid id, DateOnly date, string site = "lan")
    {
        using var response = await session.Get($"{Path(site, id)}/availability?date={Text(date)}");
        var body = await Body(response);
        Assert.Equal(Text(date), body.GetProperty("date").GetString());
        Assert.Equal("America/Chicago", body.GetProperty("timeZone").GetString());
        return [.. body.GetProperty("starts").EnumerateArray().Select(x => x.GetString()!)];
    }

    [DbFact]
    public async Task The_starts_leave_the_appointment_itself_out_of_the_ones_that_take_time()
    {
        var (session, _) = await SignedIn();
        var day = Bookings.NextDay(database);
        var row = await Seed(Site.Lan, day, hour: 10, hours: 2);
        await Bookings.Existing(database, day, hour: 14, hours: 2);

        var starts = await Starts(session, row.Id, day);

        // Its own 10:00 to 12:00 is free for it (09:00 would overlap it, and is open too), another's 14:00-16:00 is not.
        Assert.Contains("09:00", starts);
        Assert.Contains("10:00", starts);
        Assert.Contains("11:00", starts);
        Assert.DoesNotContain("13:00", starts);
        Assert.DoesNotContain("14:00", starts);
        Assert.DoesNotContain("15:00", starts);
        Assert.Contains("16:00", starts);
        Assert.Contains("08:00", starts);
    }

    [DbFact]
    public async Task A_whole_home_install_is_offered_only_the_opening_start_and_only_on_a_free_day()
    {
        var (session, _) = await SignedIn();
        var free = Bookings.NextDay(database);
        var busy = Bookings.NextDay(database);
        var whole = await Seed(Site.Lan, free, hour: 8, hours: 12, kind: BookingKinds.WholeHomeInstall);
        await Bookings.Existing(database, busy, hour: 9, hours: 2);

        Assert.Equal(["08:00"], await Starts(session, whole.Id, free));
        Assert.Empty(await Starts(session, whole.Id, busy));
    }

    [DbFact]
    public async Task A_blackout_a_past_date_and_a_date_too_far_ahead_have_no_starts()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());
        var blackout = Bookings.NextDay(database);
        await using (var db = database.Lan())
        {
            db.BlackoutDates.Add(new BlackoutDate { Date = blackout, Reason = "test" });
            await db.SaveChangesAsync();
        }

        Assert.Empty(await Starts(session, row.Id, blackout));
        Assert.Empty(await Starts(session, row.Id, new DateOnly(2026, 11, 22)));
        Assert.Empty(await Starts(session, row.Id, new DateOnly(2027, 6, 1)));

        // The car site has its own opening hours, the same as lan's seed: every hour from 08:00 to 18:00.
        var car = await Seed(Site.Car, FarDay());
        string[] everyHour = [.. Enumerable.Range(8, 11).Select(hour => $"{hour:00}:00")];
        Assert.Equal(everyHour, await Starts(session, car.Id, Bookings.NextDay(database), "car"));
    }

    [DbTheory]
    [InlineData("")]
    [InlineData("?date=")]
    [InlineData("?date=2028-1-1")]
    [InlineData("?date=0001-01-01")]
    [InlineData("?date=9999-12-31")]
    [InlineData("?date=2028-01-01&date=2028-01-02")]
    [InlineData("?date=2028-02-30")]
    public async Task A_missing_or_bad_date_is_a_400_before_anything_is_built_around_it(string query)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var response = await session.Get($"{Path("lan", row.Id)}/availability{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("date", out _));
    }

    // ---- the update: status and notes ----

    [DbFact]
    public async Task A_move_changes_the_status_writes_history_and_an_audit_row_and_answers_with_the_new_detail()
    {
        var (session, email) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", "Confirmed"));

        var body = await Body(response);
        Assert.Equal("Confirmed", body.GetProperty("status").GetString());
        Assert.True(body.GetProperty("updatedAt").GetDateTimeOffset() > Version);
        Assert.Equal(
            AppointmentWorkflow.AllowedFrom(AppointmentStatus.Confirmed).Select(x => x.ToString()),
            body.GetProperty("allowedStatuses").EnumerateArray().Select(x => x.GetString()));

        var stored = await Stored(Site.Lan, row.Id);
        Assert.Equal(AppointmentStatus.Confirmed, stored.Status);

        var history = Assert.Single(await HistoryOf(Site.Lan, row.Id));
        Assert.Equal(email, history.Actor);
        Assert.Equal(AppointmentStatus.Scheduled, history.FromStatus);
        Assert.Equal(AppointmentStatus.Confirmed, history.ToStatus);
        Assert.Null(history.FromStartsAt);
        Assert.Null(history.ToStartsAt);
        Assert.Null(history.Note);

        var audit = Assert.Single(await AuditFor(row.Id));
        Assert.Equal("appointment-update", audit.Action);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal(email, audit.Actor);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal("Scheduled", data.GetProperty("from").GetString());
        Assert.Equal("Confirmed", data.GetProperty("to").GetString());
        Assert.False(data.GetProperty("notesChanged").GetBoolean());
    }

    [DbFact]
    public async Task A_notes_only_save_is_a_history_row_with_the_same_status_and_never_logs_the_text()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay(), notes: "old note");

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", notes: "Call before 5 SECRET-TEXT"));

        Assert.Equal("Call before 5 SECRET-TEXT", (await Body(response)).GetProperty("notes").GetString());
        var history = Assert.Single(await HistoryOf(Site.Lan, row.Id));
        Assert.Equal(AppointmentStatus.Scheduled, history.FromStatus);
        Assert.Equal(AppointmentStatus.Scheduled, history.ToStatus);
        Assert.Null(history.Note);
        var audit = Assert.Single(await AuditFor(row.Id));
        Assert.DoesNotContain("SECRET-TEXT", audit.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("old note", audit.Data, StringComparison.Ordinal);
        Assert.True(JsonDocument.Parse(audit.Data).RootElement.GetProperty("notesChanged").GetBoolean());
    }

    [DbFact]
    public async Task Blank_notes_clear_them_and_notes_that_did_not_change_are_nothing_to_change()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay(), notes: "same");

        using var same = await Patch(session, "lan", row.Id, Change("Scheduled", notes: "same"));
        using var cleared = await Patch(session, "lan", row.Id, Change("Scheduled", notes: "  "));

        Assert.StartsWith("Nothing to change", await Detail(same));
        Assert.Equal(JsonValueKind.Null, (await Body(cleared)).GetProperty("notes").ValueKind);
        Assert.Null((await Stored(Site.Lan, row.Id)).Notes);
    }

    [DbFact]
    public async Task A_save_that_changes_nothing_is_a_409_and_writes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var sameStatus = await Patch(session, "lan", row.Id, Change("Scheduled", "Scheduled"));

        Assert.StartsWith("Nothing to change", await Detail(sameStatus));
        Assert.Empty(await HistoryOf(Site.Lan, row.Id));
        Assert.Empty(await AuditFor(row.Id));
        Assert.Equal(Version, (await Stored(Site.Lan, row.Id)).UpdatedAt);
    }

    [DbFact]
    public async Task A_move_the_workflow_does_not_allow_is_a_409_with_a_sentence()
    {
        var (session, _) = await SignedIn();
        var done = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.Completed);
        var missed = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.NoShow);

        using var fromCompleted = await Patch(session, "lan", done.Id, Change("Completed", "Scheduled"));
        using var fromNoShow = await Patch(session, "lan", missed.Id, Change("NoShow", "Completed"));

        Assert.Equal("This appointment is completed; it can't move to scheduled.", await Detail(fromCompleted));
        Assert.Equal("This appointment is no show; it can't move to completed.", await Detail(fromNoShow));
        Assert.Equal(AppointmentStatus.Completed, (await Stored(Site.Lan, done.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, done.Id));
    }

    [DbFact]
    public async Task A_stale_status_or_version_is_a_409_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var staleStatus = await Patch(session, "lan", row.Id, Change("Confirmed", "InProgress"));
        using var staleVersion = await Patch(session, "lan", row.Id, Change("Scheduled", "Confirmed", version: Version.AddSeconds(-1)));

        Assert.Equal("This appointment changed since you opened it; reload it.", await Detail(staleStatus));
        Assert.Equal("This appointment changed since you opened it; reload it.", await Detail(staleVersion));
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, row.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task Two_admins_saving_the_same_version_get_one_200_and_one_409()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        var results = await Task.WhenAll(
            Patch(first, "lan", row.Id, Change("Scheduled", "Confirmed")),
            Patch(second, "lan", row.Id, Change("Scheduled", "Confirmed")));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            results.Select(result => result.StatusCode).OrderBy(code => (int)code));
        Assert.Single(await HistoryOf(Site.Lan, row.Id));
        Assert.Single(await AuditFor(row.Id));
        foreach (var result in results)
        {
            result.Dispose();
        }
    }

    [DbFact]
    public async Task Two_admins_writing_notes_over_each_other_at_one_status_get_one_409()
    {
        var (first, _) = await SignedIn();
        var (second, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        var results = await Task.WhenAll(
            Patch(first, "lan", row.Id, Change("Scheduled", notes: "from one")),
            Patch(second, "lan", row.Id, Change("Scheduled", notes: "from two")));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            results.Select(result => result.StatusCode).OrderBy(code => (int)code));
        foreach (var result in results)
        {
            result.Dispose();
        }
    }

    [DbTheory]
    [InlineData("confirmed")]
    [InlineData("Rescheduled")]
    [InlineData("3")]
    public async Task A_status_that_is_not_an_enum_name_is_a_400_and_writes_nothing(string status)
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", status));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("status", out _));
        Assert.Equal(Version, (await Stored(Site.Lan, row.Id)).UpdatedAt);
    }

    [DbFact]
    public async Task A_body_with_nothing_to_save_a_lone_date_or_a_missing_version_is_a_400()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Lan, FarDay());

        using var empty = await Patch(session, "lan", row.Id, Change("Scheduled"));
        using var lone = await Patch(session, "lan", row.Id, Change("Scheduled", date: "2026-12-01"));
        using var noVersion = await Patch(session, "lan", row.Id, new JsonObject { ["status"] = "Confirmed", ["expectedStatus"] = "Scheduled" });
        using var notAnObject = await Patch(session, "lan", row.Id, new JsonArray());

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, lone.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noVersion.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notAnObject.StatusCode);
    }

    [DbFact]
    public async Task A_save_for_one_site_never_writes_the_other()
    {
        var (session, _) = await SignedIn();
        var lan = await Seed(Site.Lan, FarDay());
        var car = await Seed(Site.Car, FarDay());

        using var wrongSite = await Patch(session, "car", lan.Id, Change("Scheduled", "Confirmed"));
        using var right = await Patch(session, "car", car.Id, Change("Scheduled", "Confirmed"));

        await FormsHost.AssertProblem(wrongSite, HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, lan.Id)).Status);
        Assert.Equal(AppointmentStatus.Confirmed, (await Stored(Site.Car, car.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, lan.Id));
        Assert.Single(await HistoryOf(Site.Car, car.Id));
    }

    // ---- the update: giving a time back and taking it again ----

    [DbFact]
    public async Task Reopening_a_cancelled_appointment_into_another_ones_time_is_a_409()
    {
        var (session, _) = await SignedIn();
        var day = FarDay();
        var cancelled = await Seed(Site.Lan, day, hour: 10, hours: 2, status: AppointmentStatus.Cancelled);
        var taken = await Seed(Site.Lan, day, hour: 11, hours: 2);

        using var response = await Patch(session, "lan", cancelled.Id, Change("Cancelled", "Scheduled"));

        Assert.Equal("That time isn't available.", await Detail(response));
        Assert.Equal(AppointmentStatus.Cancelled, (await Stored(Site.Lan, cancelled.Id)).Status);
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, taken.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, cancelled.Id));
        Assert.Empty(await AuditFor(cancelled.Id));
    }

    [DbFact]
    public async Task Reopening_a_past_appointment_that_clashes_with_nothing_is_allowed_whatever_the_hours_are_now()
    {
        var (session, _) = await SignedIn();
        // A day already gone (the host's clock is 2026-11-23) and an hour before the hours open.
        var day = new DateOnly(2026, 11, 10);
        var missed = await Seed(Site.Lan, day, hour: 6, hours: 1, status: AppointmentStatus.NoShow);

        using var response = await Patch(session, "lan", missed.Id, Change("NoShow", "Scheduled"));

        Assert.Equal("Scheduled", (await Body(response)).GetProperty("status").GetString());
    }

    [DbFact]
    public async Task Reopening_an_appointment_whose_quote_has_another_one_is_a_409_from_the_quote_index()
    {
        var (session, _) = await SignedIn();
        var first = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.Cancelled, withQuote: true);
        var second = await Seed(Site.Lan, FarDay(), quoteId: first.QuoteId);

        using var response = await Patch(session, "lan", first.Id, Change("Cancelled", "Scheduled"));

        Assert.Equal("This quote already has an appointment.", await Detail(response));
        Assert.Equal(AppointmentStatus.Cancelled, (await Stored(Site.Lan, first.Id)).Status);
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, second.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, first.Id));
        Assert.Empty(await AuditFor(first.Id));
    }

    [DbFact]
    public async Task A_review_lets_go_of_the_time_and_settling_it_takes_the_time_again()
    {
        var (session, _) = await SignedIn();
        var day = FarDay();
        var review = await Seed(Site.Lan, day, hour: 10, hours: 2);

        using var toReview = await Patch(session, "lan", review.Id, Change("Scheduled", "NeedsReview"));
        Assert.Equal("NeedsReview", (await Body(toReview)).GetProperty("status").GetString());

        // The time is free now: another appointment can take it.
        var other = await Seed(Site.Lan, day, hour: 11, hours: 2);
        var version = (await Stored(Site.Lan, review.Id)).UpdatedAt;

        using var clash = await Patch(session, "lan", review.Id, Change("NeedsReview", "Confirmed", version: version));
        using var cancel = await Patch(session, "lan", review.Id, Change("NeedsReview", "Cancelled", version: version));

        Assert.Equal("That time isn't available.", await Detail(clash));
        Assert.Equal("Cancelled", (await Body(cancel)).GetProperty("status").GetString());
        Assert.Equal(AppointmentStatus.Scheduled, (await Stored(Site.Lan, other.Id)).Status);
        Assert.Equal(2, (await HistoryOf(Site.Lan, review.Id)).Count);
    }

    private async Task SetQuoteStatus(Guid quoteId, QuoteStatus status)
    {
        await using var db = database.Lan();
        await db.Quotes.Where(q => q.Id == quoteId).ExecuteUpdateAsync(set => set.SetProperty(q => q.Status, status));
    }

    [DbFact]
    public async Task An_appointment_of_a_rejected_quote_does_not_take_a_holding_status_again_but_can_be_settled_otherwise()
    {
        var (session, _) = await SignedIn();
        var review = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.NeedsReview, withQuote: true);
        await SetQuoteStatus(review.QuoteId!.Value, QuoteStatus.Rejected);

        using var refused = await Patch(session, "lan", review.Id, Change("NeedsReview", "Scheduled"));
        using var cancelled = await Patch(session, "lan", review.Id, Change("NeedsReview", "Cancelled"));

        Assert.Equal("This appointment's quote is rejected. Reopen the quote first.", await Detail(refused));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("Cancelled", (await Body(cancelled)).GetProperty("status").GetString());
    }

    [DbFact]
    public async Task A_refused_move_for_a_rejected_quote_writes_nothing()
    {
        var (session, _) = await SignedIn();
        var review = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.NeedsReview, withQuote: true);
        await SetQuoteStatus(review.QuoteId!.Value, QuoteStatus.Rejected);

        using var response = await Patch(session, "lan", review.Id, Change("NeedsReview", "Confirmed"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(AppointmentStatus.NeedsReview, (await Stored(Site.Lan, review.Id)).Status);
        Assert.Empty(await HistoryOf(Site.Lan, review.Id));
        Assert.Empty(await AuditFor(review.Id));
    }

    [DbFact]
    public async Task An_appointment_of_an_approved_quote_takes_a_holding_status_again()
    {
        var (session, _) = await SignedIn();
        var review = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.NeedsReview, withQuote: true);

        using var response = await Patch(session, "lan", review.Id, Change("NeedsReview", "Scheduled"));

        Assert.Equal("Scheduled", (await Body(response)).GetProperty("status").GetString());
    }

    [DbFact]
    public async Task A_move_into_a_holding_status_waits_for_a_rejection_that_has_the_quote_row_and_is_then_refused()
    {
        var (session, _) = await SignedIn();
        var review = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.NeedsReview, withQuote: true);

        // The rejection's transaction, held open: its conditional update has the quote row.
        await using var rejection = database.Lan();
        await using var transaction = await rejection.Database.BeginTransactionAsync();
        await rejection.Quotes.Where(q => q.Id == review.QuoteId).ExecuteUpdateAsync(set => set.SetProperty(q => q.Status, QuoteStatus.Rejected));

        var move = Patch(session, "lan", review.Id, Change("NeedsReview", "Scheduled"));
        await Task.Delay(1500);
        Assert.False(move.IsCompleted, "the move must wait for the rejection's lock on the quote");

        await transaction.CommitAsync();
        using var response = await move;

        Assert.Equal("This appointment's quote is rejected. Reopen the quote first.", await Detail(response));
        Assert.Equal(AppointmentStatus.NeedsReview, (await Stored(Site.Lan, review.Id)).Status);
    }

    // ---- the update: a new time ----

    [DbFact]
    public async Task A_reschedule_keeps_the_length_writes_the_old_and_new_start_and_audits_them()
    {
        var (session, email) = await SignedIn();
        var from = FarDay();
        var to = Bookings.NextDay(database);
        var row = await Seed(Site.Lan, from, hour: 9, hours: 3, kind: BookingKinds.DropsOnlyInstall, notes: "keep");

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(to), time: "13:00"));

        var body = await Body(response);
        var start = BusinessTime.ToInstant(to, new TimeOnly(13, 0));
        Assert.Equal(start, body.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(start.AddHours(3), body.GetProperty("endsAt").GetDateTimeOffset());
        var stored = await Stored(Site.Lan, row.Id);
        Assert.Equal(start, stored.StartsAt);
        Assert.Equal(start.AddHours(3), stored.EndsAt);
        Assert.Equal("keep", stored.Notes);
        Assert.Equal(AppointmentStatus.Scheduled, stored.Status);

        var history = Assert.Single(await HistoryOf(Site.Lan, row.Id));
        Assert.Equal(email, history.Actor);
        Assert.Equal(AppointmentStatus.Scheduled, history.FromStatus);
        Assert.Equal(AppointmentStatus.Scheduled, history.ToStatus);
        Assert.Equal(BusinessTime.ToInstant(from, new TimeOnly(9, 0)), history.FromStartsAt);
        Assert.Equal(start, history.ToStartsAt);

        var data = JsonDocument.Parse(Assert.Single(await AuditFor(row.Id)).Data).RootElement;
        Assert.Equal(BusinessTime.ToInstant(from, new TimeOnly(9, 0)), data.GetProperty("fromStartsAt").GetDateTimeOffset());
        Assert.Equal(start, data.GetProperty("toStartsAt").GetDateTimeOffset());
    }

    [DbFact]
    public async Task An_appointment_may_move_within_its_own_window()
    {
        var (session, _) = await SignedIn();
        var day = Bookings.NextDay(database);
        var row = await Seed(Site.Lan, day, hour: 10, hours: 2);

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(day), time: "11:00"));

        Assert.Equal(BusinessTime.ToInstant(day, new TimeOnly(11, 0)), (await Body(response)).GetProperty("startsAt").GetDateTimeOffset());
    }

    [DbFact]
    public async Task A_reschedule_into_another_appointments_time_is_a_409_and_changes_nothing()
    {
        var (session, _) = await SignedIn();
        var day = Bookings.NextDay(database);
        var row = await Seed(Site.Lan, FarDay(), hour: 9, hours: 2);
        await Bookings.Existing(database, day, hour: 13, hours: 2);

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(day), time: "14:00"));

        Assert.Equal("That time isn't available.", await Detail(response));
        Assert.Equal(Version, (await Stored(Site.Lan, row.Id)).UpdatedAt);
        Assert.Empty(await HistoryOf(Site.Lan, row.Id));
    }

    [DbFact]
    public async Task A_reschedule_follows_the_opening_rules_and_blackouts_like_a_customer()
    {
        var (session, _) = await SignedIn();
        var open = Bookings.NextDay(database);
        var closed = Bookings.NextDay(database);
        await using (var db = database.Lan())
        {
            db.BlackoutDates.Add(new BlackoutDate { Date = closed, Reason = "holiday" });
            await db.SaveChangesAsync();
        }

        var row = await Seed(Site.Lan, FarDay());

        using var offGrid = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(open), time: "08:30"));
        using var afterHours = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(open), time: "19:00"));
        using var blackout = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(closed), time: "09:00"));
        using var past = await Patch(session, "lan", row.Id, Change("Scheduled", date: "2026-11-22", time: "09:00"));
        using var farAhead = await Patch(session, "lan", row.Id, Change("Scheduled", date: "2027-06-01", time: "09:00"));
        using var skipped = await Patch(session, "lan", row.Id, Change("Scheduled", date: "2027-03-14", time: "02:00"));

        await AssertInvalid(offGrid, "time", "We have no appointments at that time.");
        await AssertInvalid(afterHours, "time", "We have no appointments at that time.");
        await AssertInvalid(blackout, "date", "We have no appointments on that date.");
        await AssertInvalid(past, "date", "Choose a date and time that are still ahead.");
        await AssertInvalid(farAhead, "date", "Appointments can be booked up to 90 days ahead.");
        Assert.Equal(HttpStatusCode.BadRequest, skipped.StatusCode);
        Assert.Equal(Version, (await Stored(Site.Lan, row.Id)).UpdatedAt);
    }

    private static async Task AssertInvalid(HttpResponseMessage response, string field, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await AdminSession.Json(response)).GetProperty("errors");
        Assert.Equal(message, errors.GetProperty(field)[0].GetString());
    }

    [DbFact]
    public async Task A_whole_home_install_moves_only_to_an_opening_start_on_a_free_day()
    {
        var (session, _) = await SignedIn();
        var target = Bookings.NextDay(database);
        var busy = Bookings.NextDay(database);
        await Bookings.Existing(database, busy, hour: 15, hours: 1);
        var row = await Seed(Site.Lan, FarDay(), hour: 8, hours: 12, kind: BookingKinds.WholeHomeInstall);

        using var late = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(target), time: "09:00"));
        using var onBusyDay = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(busy), time: "08:00"));
        using var opening = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(target), time: "08:00"));

        await AssertInvalid(late, "time", "We have no appointments at that time.");
        Assert.Equal("That time isn't available.", await Detail(onBusyDay));
        var stored = await Stored(Site.Lan, row.Id);
        Assert.Equal(HttpStatusCode.OK, opening.StatusCode);
        Assert.Equal(BusinessTime.ToInstant(target, new TimeOnly(8, 0)), stored.StartsAt);
        Assert.Equal(TimeSpan.FromHours(12), stored.EndsAt - stored.StartsAt);
    }

    [DbFact]
    public async Task A_cancelled_or_started_appointment_is_not_given_a_new_time_but_may_be_reopened_with_one()
    {
        var (session, _) = await SignedIn();
        var target = Bookings.NextDay(database);
        var cancelled = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.Cancelled);
        var started = await Seed(Site.Lan, FarDay(), status: AppointmentStatus.InProgress);

        using var cancelledMove = await Patch(session, "lan", cancelled.Id, Change("Cancelled", date: Text(target), time: "09:00"));
        using var startedMove = await Patch(session, "lan", started.Id, Change("InProgress", date: Text(target), time: "09:00"));
        using var reopened = await Patch(session, "lan", cancelled.Id, Change("Cancelled", "Scheduled", date: Text(target), time: "09:00"));

        Assert.Equal("This appointment is cancelled; it can't be given a new time.", await Detail(cancelledMove));
        Assert.Equal("This appointment is in progress; it can't be given a new time.", await Detail(startedMove));
        var body = await Body(reopened);
        Assert.Equal("Scheduled", body.GetProperty("status").GetString());
        Assert.Equal(BusinessTime.ToInstant(target, new TimeOnly(9, 0)), body.GetProperty("startsAt").GetDateTimeOffset());
        var history = Assert.Single(await HistoryOf(Site.Lan, cancelled.Id));
        Assert.Equal(AppointmentStatus.Cancelled, history.FromStatus);
        Assert.Equal(AppointmentStatus.Scheduled, history.ToStatus);
        Assert.NotNull(history.ToStartsAt);
    }

    [DbFact]
    public async Task A_reschedule_across_the_november_clock_change_keeps_the_length_and_stores_the_right_instants()
    {
        var (session, _) = await SignedIn();

        // Sunday 2026-11-01 02:00 CDT becomes 01:00 CST. Saturday's 09:00 is UTC-5, Monday's is UTC-6.
        host.Time.Set(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero));
        var saturday = new DateOnly(2026, 10, 31);
        var monday = new DateOnly(2026, 11, 2);
        var row = await Seed(Site.Lan, saturday, hour: 9, hours: 2);
        Assert.Equal(new DateTimeOffset(2026, 10, 31, 14, 0, 0, TimeSpan.Zero), (await Stored(Site.Lan, row.Id)).StartsAt);

        using var response = await Patch(session, "lan", row.Id, Change("Scheduled", date: Text(monday), time: "09:00"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await Stored(Site.Lan, row.Id);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 15, 0, 0, TimeSpan.Zero), stored.StartsAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 17, 0, 0, TimeSpan.Zero), stored.EndsAt);
        Assert.Equal(new DateOnly(2026, 11, 2), BusinessTime.LocalDate(stored.StartsAt));
        Assert.Equal(11, BusinessTime.ToLocal(stored.EndsAt).Hour);

        // The hour that happens twice, and the one that is skipped on the other date, are refused.
        using var repeated = await Patch(
            session,
            "lan",
            row.Id,
            Change("Scheduled", date: "2026-11-01", time: "01:00", version: stored.UpdatedAt));
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
    }

    [DbFact]
    public async Task A_car_appointment_moves_to_a_time_in_car_own_hours_and_a_time_off_them_is_refused()
    {
        var (session, _) = await SignedIn();
        var row = await Seed(Site.Car, FarDay());
        var day = Bookings.NextDay(database);

        using var off = await Patch(session, "car", row.Id, Change("Scheduled", date: Text(day), time: "09:30"));
        using var move = await Patch(session, "car", row.Id, Change("Scheduled", date: Text(day), time: "09:00"));

        await AssertInvalid(off, "time", "We have no appointments at that time.");
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal(BusinessTime.ToInstant(day, new TimeOnly(9, 0)), (await Stored(Site.Car, row.Id)).StartsAt);
    }

    [DbFact]
    public async Task A_reschedule_and_a_public_booking_for_one_time_get_one_success_and_one_409()
    {
        var (session, _) = await SignedIn();
        var target = Bookings.NextDay(database);
        var row = await Seed(Site.Lan, FarDay(), hour: 9, hours: 2);
        var quote = await Bookings.NewQuote(database);

        var results = await Task.WhenAll(
            Patch(session, "lan", row.Id, Change("Scheduled", date: Text(target), time: "09:00")),
            host.Forms.Post(Bookings.Path, Bookings.Body(quote, target, "09:00")));

        var codes = results.Select(result => result.StatusCode).OrderBy(code => (int)code).ToArray();
        Assert.Equal(2, codes.Length);
        Assert.Contains(HttpStatusCode.Conflict, codes);
        Assert.Single(codes, code => code is HttpStatusCode.OK or HttpStatusCode.Created);
        foreach (var result in results)
        {
            result.Dispose();
        }

        // Whichever won, nothing overlaps.
        await using var db = database.Lan();
        var held = await db.Appointments
            .AsNoTracking()
            .Where(a => a.StartsAt >= BusinessTime.StartOfDay(target) && a.StartsAt < BusinessTime.StartOfDay(target.AddDays(1)))
            .ToListAsync();
        Assert.Single(held);
    }
}
