using System.Security.Claims;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// A site's settings as the admin sees them: the hourly labor rate (null when the stored value is not usable) and the version
// of the row, which every save moves.
public sealed record SettingsView(string Site, decimal? LaborRate, DateTimeOffset UpdatedAt);

// The settings of the business sites (core.settings), one row each, kept as a jsonb object whose only key the admin edits is
// laborRate. The route's site is untrusted and checked against lan and car. A save lands only while the row is still the one the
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

        var errors = SettingsPutValidator.Validate(input, out var put);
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

    // Inside the transaction. Returns the refusal, or null once the rate is saved (or was already the one asked for).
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

        // The rate it already is: nothing to write, and nothing worth a row in the audit log.
        var from = LaborRate.FromSettings(current.Data);
        if (from == put.LaborRate)
        {
            return null;
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var key = site.Schema();

        // Only the one key changes: the others in the object stay as they are. The version is the condition, so two saves from
        // one version take turns and the second finds nothing to update.
        var rows = await core.Database.ExecuteSqlAsync(
            $$"""
            UPDATE core.settings
            SET data = jsonb_set(data, '{laborRate}', to_jsonb({{put.LaborRate}}::numeric), true), updated_at = {{now}}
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
            new { fromLaborRate = from, toLaborRate = put.LaborRate },
            cancellationToken);
        return null;
    }

    private async Task<SettingsView?> ReadAsync(Site site, CancellationToken cancellationToken)
    {
        var row = await core.Settings
            .AsNoTracking()
            .Where(setting => setting.Site == site)
            .Select(setting => new { setting.Data, setting.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new SettingsView(site.Schema(), LaborRate.FromSettings(row.Data), row.UpdatedAt);
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict() =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: ChangedSentence);
}
