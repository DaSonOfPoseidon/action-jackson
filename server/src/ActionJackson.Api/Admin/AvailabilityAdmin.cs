using System.Globalization;
using System.Security.Claims;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

public sealed record OpeningRuleView(int DayOfWeek, string Opens, string Closes, int SlotMinutes);

public sealed record BlackoutView(string Date, string Reason);

// A site's opening rules, the blackout dates from today on, and the rules' version (see AvailabilityVersion).
public sealed record AvailabilityView(
    string Site,
    string TimeZone,
    IReadOnlyList<OpeningRuleView> Rules,
    IReadOnlyList<BlackoutView> Blackouts,
    string Version);

// The admin's editor of a site's opening hours and blackout dates. The site is the route's, checked against the two
// business sites, and everything else is untrusted. Admins follow the same rules as customers: an exception to the
// hours is made by changing them, so these endpoints are the only way to open or close a day. Appointments that
// are already booked are never touched by a change of the rules.
public sealed class AvailabilityAdmin(IServiceProvider services, CoreDbContext core, AdminAudit audit, TimeProvider clock)
{
    private const string ChangedSentence = "The opening hours changed since you opened them; reload them.";
    private const string NothingSentence = "Nothing to change: these are the opening hours already.";

    public async Task<IResult> GetAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound("There is no such site.");
        }

        return Results.Json(await ViewAsync(parsedSite, cancellationToken));
    }

    public async Task<IResult> PutRulesAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound("There is no such site.");
        }

        var (input, failure) = await JsonBody.ReadAsync<AvailabilityRulesInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = AvailabilityRulesValidator.Validate(input, out var set);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = Actor(http);
        var ip = http.GetClientIp().ToString();

        IResult? refusal = null;
        await BusinessTransaction.ExecuteAsync(
            db,
            core,
            async token =>
            {
                // Two admins saving take turns: the second reads the first's rules, and its version is stale.
                await LockRulesAsync(db, parsedSite, token);

                var stored = await db.AvailabilityRules
                    .AsNoTracking()
                    .Select(rule => new OpeningRule(rule.DayOfWeek, rule.Opens, rule.Closes, rule.SlotMinutes))
                    .ToListAsync(token);
                var version = AvailabilityVersion.Of(stored);
                if (!string.Equals(version, set!.ExpectedVersion, StringComparison.Ordinal))
                {
                    refusal = Conflict(ChangedSentence);
                    return;
                }

                var next = AvailabilityVersion.Of(set.Rules);
                if (next == version)
                {
                    refusal = Conflict(NothingSentence);
                    return;
                }

                // The whole set is replaced in this one transaction: a booking reads the old set or the new one.
                db.ChangeTracker.Clear();
                await db.AvailabilityRules.ExecuteDeleteAsync(token);
                db.AvailabilityRules.AddRange(set.Rules.Select(rule => new AvailabilityRule
                {
                    DayOfWeek = (short)rule.DayOfWeek,
                    Opens = rule.Opens,
                    Closes = rule.Closes,
                    SlotMinutes = (short)rule.SlotMinutes,
                }));
                await db.SaveChangesAsync(token);

                await audit.WriteForSiteAsync(
                    parsedSite,
                    AuditActions.AvailabilityRulesUpdate,
                    AuditActions.AvailabilityEntity,
                    AuditActions.RulesId,
                    actor,
                    ip,
                    new { fromVersion = version, toVersion = next, rules = set.Rules.Count },
                    token);
            },
            cancellationToken);

        return refusal ?? Results.Json(await ViewAsync(parsedSite, cancellationToken));
    }

    public async Task<IResult> AddBlackoutAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound("There is no such site.");
        }

        var (input, failure) = await JsonBody.ReadAsync<BlackoutInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = BlackoutValidator.Validate(input, BusinessTime.LocalDate(clock.GetUtcNow()), out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = Actor(http);
        var ip = http.GetClientIp().ToString();

        IResult? refusal = null;
        await BusinessTransaction.ExecuteAsync(
            db,
            core,
            async token =>
            {
                // The day's lock, the one a booking takes: a booking that is being made for this date either
                // commits first (and is counted below) or waits for this blackout and is refused by it.
                await BookingData.LockDayAsync(db, parsedSite, request!.Date, token);

                if (await db.BlackoutDates.AnyAsync(blackout => blackout.Date == request.Date, token))
                {
                    refusal = Conflict("That date is already a blackout date.");
                    return;
                }

                var start = BusinessTime.StartOfDay(request.Date);
                var end = BusinessTime.StartOfDay(request.Date.AddDays(1));
                AppointmentStatus[] blocking = [.. AppointmentStatuses.Blocking];
                var booked = await db.Appointments.CountAsync(
                    a => blocking.Contains(a.Status) && a.StartsAt >= start && a.StartsAt < end,
                    token);
                if (booked > 0)
                {
                    var noun = booked == 1 ? "1 appointment is" : $"{booked.ToString(CultureInfo.InvariantCulture)} appointments are";
                    refusal = Conflict($"{noun} booked on {request.Date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}; move or cancel them first.");
                    return;
                }

                db.ChangeTracker.Clear();
                db.BlackoutDates.Add(new BlackoutDate { Date = request.Date, Reason = request.Reason });
                await db.SaveChangesAsync(token);

                await audit.WriteForSiteAsync(
                    parsedSite,
                    AuditActions.BlackoutAdd,
                    AuditActions.AvailabilityEntity,
                    Format(request.Date),
                    actor,
                    ip,
                    new { date = Format(request.Date), hasReason = request.Reason.Length > 0 },
                    token);
            },
            cancellationToken);

        return refusal ?? Results.Json(new BlackoutView(Format(request!.Date), request.Reason), statusCode: StatusCodes.Status201Created);
    }

    public async Task<IResult> RemoveBlackoutAsync(string site, string date, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite) || !AdminDates.TryDate(date, out var day))
        {
            return NotFound("There is no such blackout date.");
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = Actor(http);
        var ip = http.GetClientIp().ToString();

        IResult? refusal = null;
        await BusinessTransaction.ExecuteAsync(
            db,
            core,
            async token =>
            {
                var removed = await db.BlackoutDates.Where(blackout => blackout.Date == day).ExecuteDeleteAsync(token);
                if (removed == 0)
                {
                    refusal = NotFound("There is no such blackout date.");
                    return;
                }

                await audit.WriteForSiteAsync(
                    parsedSite,
                    AuditActions.BlackoutRemove,
                    AuditActions.AvailabilityEntity,
                    Format(day),
                    actor,
                    ip,
                    new { date = Format(day) },
                    token);
            },
            cancellationToken);

        return refusal ?? Results.NoContent();
    }

    private async Task<AvailabilityView> ViewAsync(Site site, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        var today = BusinessTime.LocalDate(clock.GetUtcNow());
        var rules = await db.AvailabilityRules
            .AsNoTracking()
            .Select(rule => new OpeningRule(rule.DayOfWeek, rule.Opens, rule.Closes, rule.SlotMinutes))
            .ToListAsync(cancellationToken);
        var blackouts = await db.BlackoutDates
            .AsNoTracking()
            .Where(blackout => blackout.Date >= today)
            .OrderBy(blackout => blackout.Date)
            .Select(blackout => new { blackout.Date, blackout.Reason })
            .ToListAsync(cancellationToken);
        return new AvailabilityView(
            site.Schema(),
            BusinessTime.ZoneId,
            [
                .. rules
                    .OrderBy(rule => rule.DayOfWeek)
                    .ThenBy(rule => rule.Opens)
                    .Select(rule => new OpeningRuleView(
                        rule.DayOfWeek,
                        rule.Opens.ToString("HH:mm", CultureInfo.InvariantCulture),
                        rule.Closes.ToString("HH:mm", CultureInfo.InvariantCulture),
                        rule.SlotMinutes)),
            ],
            [.. blackouts.Select(blackout => new BlackoutView(Format(blackout.Date), blackout.Reason))],
            AvailabilityVersion.Of(rules));
    }

    // Held until the transaction ends: two replacements of a site's rules take turns.
    private static Task LockRulesAsync(BusinessDbContext db, Site site, CancellationToken cancellationToken)
    {
        var key = $"{site.Schema()}:rules";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    private static string Actor(HttpContext http) =>
        http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IResult NotFound(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: detail);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);
}
