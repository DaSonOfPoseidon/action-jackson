using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// A site's settings as the admin sees them: the hourly labor rate (null when the stored value is not usable) and the version
// of the row, which every save moves. The car site's also has InstallMinutes: the base time of a car install for every service of
// the contract, in the contract's order, as it is in effect now (a service with no usable stored time shows the contract's default).
// Lan's has none (the member is left out).
public sealed record SettingsView(
    string Site,
    decimal? LaborRate,
    DateTimeOffset UpdatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, int>? InstallMinutes = null);

// The settings of the business sites (core.settings), one row each, kept as a jsonb object whose keys the admin edits are
// laborRate and, for car, installMinutes (an object of service to whole minutes). The route's site is untrusted and checked against lan and car. A save lands only while the row is still the one the
// admin saw (its updated_at, which every write moves), changes that one key and keeps every other, and is one transaction with
// its audit row. How a stored rate is read is Core's (LaborRate.FromSettings), the same copy the quote builder uses.
public sealed class SettingsAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    TimeProvider clock)
{
    private const string NotFoundSentence = "There are no such settings.";
    private const string ChangedSentence = "These settings changed since you opened them; reload them.";

    public async Task<IResult> GetAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsed))
        {
            return NotFound();
        }

        return await ReadAsync(parsed, cancellationToken) is { } view ? Results.Json(view) : NotFound();
    }

    public async Task<IResult> PutAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsed))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<SettingsPutInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = SettingsPutValidator.Validate(input, parsed, out var put);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        // The settings are in core, but the write is one transaction like every admin write: the audit row exists only with it.
        var db = SiteDbContexts.For(services, parsed);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => SaveAsync(parsed, put!, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        return await ReadAsync(parsed, cancellationToken) is { } view ? Results.Json(view) : NotFound();
    }

    // Inside the transaction. Returns the refusal, or null once the settings are saved (or already were what was asked for).
    private async Task<IResult?> SaveAsync(Site site, SettingsPut put, string actor, string ip, CancellationToken cancellationToken)
    {
        var current = await core.Settings
            .AsNoTracking()
            .Where(setting => setting.Site == site)
            .Select(setting => new { setting.Data, setting.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = put.ExpectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict();
        }

        // What it already is: nothing to write, and nothing worth a row in the audit log.
        var from = LaborRate.FromSettings(current.Data);
        var rateChanged = from != put.LaborRate;
        var changedTimes = ChangedTimes(site, current.Data, put);
        if (!rateChanged && changedTimes.Count == 0)
        {
            return null;
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var key = site.Schema();

        // Only the keys that change are written: the others in the object stay as they are, and so do the times of the services the
        // save did not change. The version is the condition, so two saves from one version take turns and the second finds nothing
        // to update; the merged times are built from the row read above, which that condition keeps current.
        var timesJson = changedTimes.Count == 0 ? "{}" : MergeTimes(current.Data, changedTimes);
        var hasTimes = changedTimes.Count > 0;
        var rows = await core.Database.ExecuteSqlAsync(
            $$"""
            UPDATE core.settings
            SET data = jsonb_set(
                    CASE WHEN {{rateChanged}} THEN jsonb_set(data, '{laborRate}', to_jsonb({{put.LaborRate}}::numeric), true) ELSE data END,
                    '{installMinutes}',
                    CASE WHEN {{hasTimes}} THEN {{timesJson}}::jsonb ELSE COALESCE(data -> 'installMinutes', 'null'::jsonb) END,
                    {{hasTimes}}),
                updated_at = {{now}}
            WHERE site = {{key}} AND updated_at = {{expectedAt}}
            """,
            cancellationToken);
        if (rows == 0)
        {
            return Conflict();
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.SettingsUpdate,
            AuditActions.SettingsEntity,
            AuditActions.LaborRateId,
            actor,
            ip,
            site == Site.Car
                ? new { fromLaborRate = from, toLaborRate = put.LaborRate, installMinutesChanged = changedTimes.Keys.ToArray() }
                : (object)new { fromLaborRate = from, toLaborRate = put.LaborRate },
            cancellationToken);
        return null;
    }

    // The services whose time the save changes, in the contract's order, with their new minutes: those named whose effective time
    // now is not the one asked for.
    private static Dictionary<string, int> ChangedTimes(Site site, string data, SettingsPut put)
    {
        var changed = new Dictionary<string, int>(StringComparer.Ordinal);
        if (site != Site.Car || put.InstallMinutes is null)
        {
            return changed;
        }

        var options = CarOptions.Instance;
        var effective = CarInstallLength.BaseMinutes(data, options.Quote.Services, options.Limits.Booking.InstallMinutes!);
        foreach (var service in options.Quote.Services)
        {
            if (put.InstallMinutes.TryGetValue(service.Value, out var minutes) && effective[service.Value] != minutes)
            {
                changed[service.Value] = minutes;
            }
        }

        return changed;
    }

    // The stored installMinutes object (every other key in it kept, as typed) with the changed services set; a stored value that
    // is not an object is replaced by one.
    private static string MergeTimes(string data, Dictionary<string, int> changed)
    {
        JsonObject times = [];
        try
        {
            if (JsonNode.Parse(data) is JsonObject root && root["installMinutes"] is JsonObject stored)
            {
                times = (JsonObject)stored.DeepClone();
            }
        }
        catch (JsonException)
        {
            // Unreadable settings hold no times to keep.
        }

        foreach (var (service, minutes) in changed)
        {
            times[service] = minutes;
        }

        return times.ToJsonString();
    }

    private async Task<SettingsView?> ReadAsync(Site site, CancellationToken cancellationToken)
    {
        var row = await core.Settings
            .AsNoTracking()
            .Where(setting => setting.Site == site)
            .Select(setting => new { setting.Data, setting.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var options = CarOptions.Instance;
        return new SettingsView(
            site.Schema(),
            LaborRate.FromSettings(row.Data),
            row.UpdatedAt,
            site == Site.Car ? CarInstallLength.BaseMinutes(row.Data, options.Quote.Services, options.Limits.Booking.InstallMinutes!) : null);
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict() =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: ChangedSentence);
}
