using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The admin's opening-hours endpoints. Each test has a database of its own: saving the rules or adding a blackout
// changes what every other test of a shared database would read.
public class AvailabilityAdminTests
{
    private static string Path(string site, string rest = "") => $"/api/admin/{site}/availability{rest}";

    // The host's clock is 2026-11-23 12:00 UTC: Monday the 23rd, 06:00 in Chicago.
    private static readonly DateOnly Today = new(2026, 11, 23);

    private sealed class Harness(OwnDatabase owned, AdminHost host, AdminSession session, string email) : IAsyncDisposable
    {
        public TestDatabase Database => owned.Database;

        public AdminHost Host => host;

        public AdminSession Session => session;

        public string Email => email;

        public static async Task<Harness> Create()
        {
            var owned = await OwnDatabase.Create();
            var host = new AdminHost(owned.Database);
            var user = await host.CreateUserAsync();
            var session = host.NewSession();
            using var response = await session.SignIn(user.Email!);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return new Harness(owned, host, session, user.Email!);
        }

        public async ValueTask DisposeAsync()
        {
            host.Dispose();
            await owned.DisposeAsync();
        }

        public async Task<JsonElement> View(string site = "lan")
        {
            using var response = await session.Get(Path(site));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await AdminSession.Json(response);
        }

        public Task<HttpResponseMessage> PutRules(string site, JsonNode body, bool withToken = true) =>
            session.Send(HttpMethod.Put, Path(site, "/rules"), body, withToken);

        public Task<HttpResponseMessage> AddBlackout(string site, string? date, string? reason = null, AdminSession? as_ = null)
        {
            var body = new JsonObject { ["date"] = date };
            if (reason is not null)
            {
                body["reason"] = reason;
            }

            return (as_ ?? session).Send(HttpMethod.Post, Path(site, "/blackouts"), body, withToken: true);
        }

        public Task<HttpResponseMessage> RemoveBlackout(string site, string date) =>
            session.Send(HttpMethod.Delete, Path(site, $"/blackouts/{date}"), body: null, withToken: true);

        public async Task<List<AuditLogEntry>> Audit(string entityId)
        {
            await using var core = Database.Core();
            return await core.AuditLog.AsNoTracking()
                .Where(row => row.EntityType == "availability" && row.EntityId == entityId)
                .OrderBy(row => row.Id)
                .ToListAsync();
        }
    }

    private static JsonObject Rule(int day, string opens = "08:00", string closes = "18:00", int slot = 60) =>
        new() { ["dayOfWeek"] = day, ["opens"] = opens, ["closes"] = closes, ["slotMinutes"] = slot };

    private static JsonObject Rules(string version, params JsonObject[] rules) =>
        new() { ["expectedVersion"] = version, ["rules"] = new JsonArray([.. rules.Select(rule => (JsonNode)rule)]) };

    private static string[] Dates(JsonElement view) =>
        [.. view.GetProperty("blackouts").EnumerateArray().Select(x => x.GetProperty("date").GetString()!)];

    private static async Task<string> Problem(HttpResponseMessage response, HttpStatusCode status) =>
        (await FormsHost.AssertProblem(response, status)).GetProperty("detail").GetString()!;

    // ---- who may call ----

    [DbFact]
    public async Task Signed_out_every_endpoint_is_a_401_and_a_write_without_the_token_is_a_400()
    {
        await using var h = await Harness.Create();
        var stranger = h.Host.NewSession();

        using var get = await stranger.Get(Path("lan"));
        using var put = await stranger.Send(HttpMethod.Put, Path("lan", "/rules"), Rules("x", Rule(1)), withToken: false);
        using var post = await stranger.Send(HttpMethod.Post, Path("lan", "/blackouts"), new JsonObject { ["date"] = "2026-12-25" }, withToken: false);
        using var delete = await stranger.Send(HttpMethod.Delete, Path("lan", "/blackouts/2026-12-25"), null, withToken: false);

        await FormsHost.AssertProblem(get, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(put, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(post, HttpStatusCode.Unauthorized);
        await FormsHost.AssertProblem(delete, HttpStatusCode.Unauthorized);

        var version = (await h.View()).GetProperty("version").GetString()!;
        using var noPut = await h.PutRules("lan", Rules(version, Rule(1)), withToken: false);
        using var noPost = await h.Session.Send(HttpMethod.Post, Path("lan", "/blackouts"), new JsonObject { ["date"] = "2026-12-25" }, withToken: false);
        using var noDelete = await h.Session.Send(HttpMethod.Delete, Path("lan", "/blackouts/2026-12-25"), null, withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, noPut.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noPost.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noDelete.StatusCode);
        Assert.Equal(7, (await h.View()).GetProperty("rules").GetArrayLength());
        Assert.Empty(Dates(await h.View()));
    }

    [DbTheory]
    [InlineData("main")]
    [InlineData("dev")]
    [InlineData("LAN")]
    [InlineData("lan%20")]
    public async Task An_unknown_site_is_a_404_for_every_endpoint(string site)
    {
        await using var h = await Harness.Create();

        using var get = await h.Session.Get(Path(site));
        using var put = await h.PutRules(site, Rules("x", Rule(1)));
        using var post = await h.AddBlackout(site, "2026-12-25");
        using var delete = await h.RemoveBlackout(site, "2026-12-25");

        await FormsHost.AssertProblem(get, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(put, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(post, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(delete, HttpStatusCode.NotFound);
    }

    // ---- reading ----

    [DbFact]
    public async Task The_view_has_the_seeded_lan_rules_a_version_and_the_blackouts_from_today_on()
    {
        await using var h = await Harness.Create();
        await using (var db = h.Database.Lan())
        {
            db.BlackoutDates.AddRange(
                new BlackoutDate { Date = Today.AddDays(-1), Reason = "yesterday" },
                new BlackoutDate { Date = Today.AddDays(9), Reason = "later" },
                new BlackoutDate { Date = Today, Reason = "today" });
            await db.SaveChangesAsync();
        }

        var view = await h.View();

        Assert.Equal("lan", view.GetProperty("site").GetString());
        Assert.Equal("America/Chicago", view.GetProperty("timeZone").GetString());
        var rules = view.GetProperty("rules");
        Assert.Equal(7, rules.GetArrayLength());
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], rules.EnumerateArray().Select(x => x.GetProperty("dayOfWeek").GetInt32()));
        Assert.Equal("08:00", rules[1].GetProperty("opens").GetString());
        Assert.Equal("18:00", rules[1].GetProperty("closes").GetString());
        Assert.Equal(60, rules[1].GetProperty("slotMinutes").GetInt32());
        Assert.Equal([Bookings.Text(Today), Bookings.Text(Today.AddDays(9))], Dates(view));
        Assert.Equal("later", view.GetProperty("blackouts")[1].GetProperty("reason").GetString());

        var stored = await h.Database.Lan().AvailabilityRules.AsNoTracking()
            .Select(rule => new OpeningRule(rule.DayOfWeek, rule.Opens, rule.Closes, rule.SlotMinutes))
            .ToListAsync();
        Assert.Equal(AvailabilityVersion.Of(stored), view.GetProperty("version").GetString());
    }

    [DbFact]
    public async Task The_car_site_has_its_own_seeded_rules_and_its_own_blackouts()
    {
        await using var h = await Harness.Create();
        await using (var db = h.Database.Car())
        {
            db.BlackoutDates.Add(new BlackoutDate { Date = Today.AddDays(3), Reason = "car only" });
            await db.SaveChangesAsync();
        }

        var car = await h.View("car");
        var lan = await h.View("lan");

        // The seed gives car lan's hours, each in its own table: every day 08:00 to 18:00 on the hour.
        Assert.Equal(7, car.GetProperty("rules").GetArrayLength());
        Assert.Equal("car", car.GetProperty("site").GetString());
        Assert.Equal([Bookings.Text(Today.AddDays(3))], Dates(car));
        Assert.Empty(Dates(lan));
        Assert.Equal(lan.GetProperty("version").GetString(), car.GetProperty("version").GetString());
    }

    // ---- the rules ----

    [DbFact]
    public async Task Saving_the_rules_replaces_the_whole_set_and_what_booking_offers_follows()
    {
        await using var h = await Harness.Create();
        var before = await h.View();
        var version = before.GetProperty("version").GetString()!;
        var monday = new DateOnly(2026, 11, 30);

        // Monday 10:00-14:00 every 2 hours, Tuesday 09:00-12:00 every 30 minutes, every other day closed.
        using var response = await h.PutRules("lan", Rules(version, Rule(1, "10:00", "14:00", 120), Rule(2, "09:00", "12:00", 30)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await AdminSession.Json(response);
        Assert.Equal([1, 2], view.GetProperty("rules").EnumerateArray().Select(x => x.GetProperty("dayOfWeek").GetInt32()));
        Assert.NotEqual(version, view.GetProperty("version").GetString());
        Assert.Equal(view.GetProperty("version").GetString(), (await h.View()).GetProperty("version").GetString());

        using var offered = await h.Host.Forms.Get($"/api/lan/availability?from={Bookings.Text(monday)}&to={Bookings.Text(monday.AddDays(2))}&kind=survey");
        var days = (await AdminSession.Json(offered)).GetProperty("days");
        Assert.Equal(["10:00", "12:00", "14:00"], days[0].GetProperty("starts").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["09:00", "09:30", "10:00", "10:30", "11:00", "11:30", "12:00"], days[1].GetProperty("starts").EnumerateArray().Select(x => x.GetString()));
        Assert.Empty(days[2].GetProperty("starts").EnumerateArray());

        var audit = Assert.Single(await h.Audit("rules"));
        Assert.Equal("availability-rules-update", audit.Action);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal(h.Email, audit.Actor);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal(version, data.GetProperty("fromVersion").GetString());
        Assert.Equal(2, data.GetProperty("rules").GetInt32());
    }

    [DbFact]
    public async Task Saving_the_rules_does_not_touch_an_appointment_that_is_already_booked()
    {
        await using var h = await Harness.Create();
        var day = Bookings.NextDay(h.Database);
        var id = await Bookings.Existing(h.Database, day, hour: 16, hours: 2);
        var version = (await h.View()).GetProperty("version").GetString()!;

        // The new hours end before the booked appointment starts.
        using var response = await h.PutRules("lan", Rules(version, Rule(0, "08:00", "12:00"), Rule(1, "08:00", "12:00"), Rule(2, "08:00", "12:00"), Rule(3, "08:00", "12:00"), Rule(4, "08:00", "12:00"), Rule(5, "08:00", "12:00"), Rule(6, "08:00", "12:00")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = h.Database.Lan();
        var stored = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
        Assert.Equal(AppointmentStatus.Scheduled, stored.Status);
        Assert.Equal(BusinessTime.ToInstant(day, new TimeOnly(16, 0)), stored.StartsAt);
    }

    [DbFact]
    public async Task A_stale_version_is_a_409_and_the_same_rules_are_nothing_to_change()
    {
        await using var h = await Harness.Create();
        var version = (await h.View()).GetProperty("version").GetString()!;
        var same = Enumerable.Range(0, 7).Select(day => Rule(day)).ToArray();

        using var stale = await h.PutRules("lan", Rules("0000", Rule(1, "09:00", "10:00")));
        using var nothing = await h.PutRules("lan", Rules(version, same));

        Assert.Equal("The opening hours changed since you opened them; reload them.", await Problem(stale, HttpStatusCode.Conflict));
        Assert.StartsWith("Nothing to change", await Problem(nothing, HttpStatusCode.Conflict));
        Assert.Equal(version, (await h.View()).GetProperty("version").GetString());
        Assert.Empty(await h.Audit("rules"));
    }

    [DbFact]
    public async Task Two_admins_saving_against_one_version_get_one_200_and_one_409()
    {
        await using var h = await Harness.Create();
        var other = h.Host.NewSession();
        var user = await h.Host.CreateUserAsync();
        using (await other.SignIn(user.Email!))
        {
        }

        var version = (await h.View()).GetProperty("version").GetString()!;

        var results = await Task.WhenAll(
            h.PutRules("lan", Rules(version, Rule(1, "09:00", "12:00"))),
            other.Send(HttpMethod.Put, Path("lan", "/rules"), Rules(version, Rule(2, "09:00", "12:00")), withToken: true));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            results.Select(result => result.StatusCode).OrderBy(code => (int)code));
        foreach (var result in results)
        {
            result.Dispose();
        }

        Assert.Equal(1, (await h.View()).GetProperty("rules").GetArrayLength());
        Assert.Single(await h.Audit("rules"));
    }

    [DbFact]
    public async Task An_empty_set_is_refused_and_the_rules_stay()
    {
        await using var h = await Harness.Create();
        var version = (await h.View()).GetProperty("version").GetString()!;

        using var empty = await h.PutRules("lan", Rules(version));
        using var missing = await h.PutRules("lan", new JsonObject { ["expectedVersion"] = version });

        foreach (var response in new[] { empty, missing })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("rules", out _));
        }

        Assert.Equal(7, (await h.View()).GetProperty("rules").GetArrayLength());
        Assert.Equal(version, (await h.View()).GetProperty("version").GetString());
    }

    [DbFact]
    public async Task A_rule_set_that_breaks_a_rule_is_a_400_naming_the_field_and_changes_nothing()
    {
        await using var h = await Harness.Create();
        var version = (await h.View()).GetProperty("version").GetString()!;

        using var bad = await h.PutRules("lan", Rules(version, Rule(1, "18:00", "08:00", 5), Rule(1), Rule(9)));

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await AdminSession.Json(bad)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("rules[0].closes", out _));
        Assert.True(errors.TryGetProperty("rules[0].slotMinutes", out _));
        Assert.True(errors.TryGetProperty("rules[2].dayOfWeek", out _));
        Assert.Equal(version, (await h.View()).GetProperty("version").GetString());
    }

    [DbFact]
    public async Task The_car_site_gets_its_first_rules_without_touching_lan()
    {
        await using var h = await Harness.Create();
        var carVersion = (await h.View("car")).GetProperty("version").GetString()!;
        var lanVersion = (await h.View("lan")).GetProperty("version").GetString()!;

        using var response = await h.PutRules("car", Rules(carVersion, Rule(6, "10:00", "14:00", 60)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await h.View("car")).GetProperty("rules").GetArrayLength());
        Assert.Equal(lanVersion, (await h.View("lan")).GetProperty("version").GetString());
        Assert.Equal(Site.Car, Assert.Single(await h.Audit("rules")).Site);
    }

    // ---- blackouts ----

    [DbFact]
    public async Task A_blackout_is_listed_closes_the_date_to_booking_and_is_audited_without_its_reason()
    {
        await using var h = await Harness.Create();
        var date = Today.AddDays(40);

        using var response = await h.AddBlackout("lan", Bookings.Text(date), "  Company retreat SECRET-REASON ");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await AdminSession.Json(response);
        Assert.Equal(Bookings.Text(date), body.GetProperty("date").GetString());
        Assert.Equal("Company retreat SECRET-REASON", body.GetProperty("reason").GetString());
        var view = await h.View();
        Assert.Equal([Bookings.Text(date)], Dates(view));

        using var offered = await h.Host.Forms.Get($"/api/lan/availability?from={Bookings.Text(date)}&to={Bookings.Text(date)}&kind=survey");
        Assert.Empty((await AdminSession.Json(offered)).GetProperty("days")[0].GetProperty("starts").EnumerateArray());

        var audit = Assert.Single(await h.Audit(Bookings.Text(date)));
        Assert.Equal("blackout-add", audit.Action);
        Assert.Equal(h.Email, audit.Actor);
        Assert.DoesNotContain("SECRET-REASON", audit.Data, StringComparison.Ordinal);
    }

    [DbFact]
    public async Task A_blackout_may_have_no_reason_and_a_date_may_be_added_once()
    {
        await using var h = await Harness.Create();
        var date = Bookings.Text(Today.AddDays(5));

        using var first = await h.AddBlackout("lan", date);
        using var second = await h.AddBlackout("lan", date, "again");
        using var other = await h.AddBlackout("car", date);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(string.Empty, (await AdminSession.Json(first)).GetProperty("reason").GetString());
        Assert.Equal("That date is already a blackout date.", await Problem(second, HttpStatusCode.Conflict));

        // The other site is its own: the same date is free there.
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Single(await h.Audit(date), row => row.Site == Site.Lan);
    }

    [DbTheory]
    [InlineData("2026-11-22")]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    [InlineData("2100-01-01")]
    [InlineData("12/25/2026")]
    [InlineData("2026-12-1")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_past_unreadable_or_out_of_range_date_is_a_400(string? date)
    {
        await using var h = await Harness.Create();

        using var response = await h.AddBlackout("lan", date);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await AdminSession.Json(response)).GetProperty("errors").TryGetProperty("date", out _));
        Assert.Empty(Dates(await h.View()));
    }

    [DbFact]
    public async Task Today_is_a_valid_blackout_date_and_a_long_reason_is_not()
    {
        await using var h = await Harness.Create();

        using var tooLong = await h.AddBlackout("lan", Bookings.Text(Today), new string('x', 201));
        using var today = await h.AddBlackout("lan", Bookings.Text(Today), "closed today");

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.Created, today.StatusCode);
    }

    [DbFact]
    public async Task A_day_with_appointments_that_hold_their_time_is_a_409_and_one_with_only_finished_ones_is_not()
    {
        await using var h = await Harness.Create();
        var booked = Bookings.NextDay(h.Database, span: 2);
        var plural = Bookings.NextDay(h.Database);
        var quiet = Bookings.NextDay(h.Database);
        await Bookings.Existing(h.Database, booked, hour: 9, hours: 2);
        await Bookings.Existing(h.Database, plural, hour: 9, hours: 2);
        await Bookings.Existing(h.Database, plural, hour: 13, hours: 2, status: AppointmentStatus.Confirmed);
        await Bookings.Existing(h.Database, quiet, hour: 9, hours: 2, status: AppointmentStatus.Cancelled);

        // An appointment on the next day is not counted for this one.
        await Bookings.Existing(h.Database, booked.AddDays(1), hour: 9, hours: 2);

        using var one = await h.AddBlackout("lan", Bookings.Text(booked));
        using var two = await h.AddBlackout("lan", Bookings.Text(plural));
        using var none = await h.AddBlackout("lan", Bookings.Text(quiet));

        Assert.Equal(
            $"1 appointment is booked on {booked.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}; move or cancel them first.",
            await Problem(one, HttpStatusCode.Conflict));
        Assert.Equal(
            $"2 appointments are booked on {plural.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}; move or cancel them first.",
            await Problem(two, HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.Created, none.StatusCode);
        Assert.Equal([Bookings.Text(quiet)], Dates(await h.View()));
        Assert.Empty(await h.Audit(Bookings.Text(booked)));
    }

    [DbFact]
    public async Task A_blackout_and_a_booking_for_one_day_never_both_succeed()
    {
        await using var h = await Harness.Create();

        for (var round = 0; round < 3; round++)
        {
            var date = Bookings.NextDay(h.Database);
            var quote = await Bookings.NewQuote(h.Database);

            var results = await Task.WhenAll(
                h.AddBlackout("lan", Bookings.Text(date), "race"),
                h.Host.Forms.Post(Bookings.Path, Bookings.Body(quote, date, "09:00")));
            var blackout = results[0].StatusCode;
            var booking = results[1].StatusCode;
            foreach (var result in results)
            {
                result.Dispose();
            }

            // Either the blackout was made first and the booking is refused, or the booking was made first and the blackout is.
            Assert.True(
                (blackout == HttpStatusCode.Created && booking == HttpStatusCode.BadRequest)
                || (blackout == HttpStatusCode.Conflict && booking == HttpStatusCode.Created),
                $"blackout {blackout}, booking {booking}");

            await using var db = h.Database.Lan();
            var hasBlackout = await db.BlackoutDates.AnyAsync(x => x.Date == date);
            var hasBooking = await db.Appointments.AnyAsync(
                a => a.StartsAt >= BusinessTime.StartOfDay(date) && a.StartsAt < BusinessTime.StartOfDay(date.AddDays(1)));
            Assert.NotEqual(hasBlackout, hasBooking);
        }
    }

    [DbFact]
    public async Task Removing_a_blackout_opens_the_date_again_and_is_audited()
    {
        await using var h = await Harness.Create();
        var date = Today.AddDays(7);
        using (await h.AddBlackout("lan", Bookings.Text(date)))
        {
        }

        using var response = await h.RemoveBlackout("lan", Bookings.Text(date));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(Dates(await h.View()));
        using var offered = await h.Host.Forms.Get($"/api/lan/availability?from={Bookings.Text(date)}&to={Bookings.Text(date)}&kind=survey");
        Assert.NotEmpty((await AdminSession.Json(offered)).GetProperty("days")[0].GetProperty("starts").EnumerateArray());
        var audit = await h.Audit(Bookings.Text(date));
        Assert.Equal(["blackout-add", "blackout-remove"], audit.Select(row => row.Action));
    }

    [DbTheory]
    [InlineData("2026-12-25")]
    [InlineData("not-a-date")]
    [InlineData("0001-01-01")]
    [InlineData("2026-1-5")]
    [InlineData("2026-12-25T00:00")]
    public async Task Removing_a_blackout_that_is_not_there_or_a_bad_date_is_a_404(string date)
    {
        await using var h = await Harness.Create();

        using var response = await h.RemoveBlackout("lan", date);

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        Assert.Empty(await h.Audit(date));
    }

    [DbFact]
    public async Task A_blackout_of_the_other_site_is_not_removed_by_this_one()
    {
        await using var h = await Harness.Create();
        var date = Bookings.Text(Today.AddDays(12));
        using (await h.AddBlackout("car", date))
        {
        }

        using var response = await h.RemoveBlackout("lan", date);

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
        Assert.Equal([date], Dates(await h.View("car")));
    }
}
