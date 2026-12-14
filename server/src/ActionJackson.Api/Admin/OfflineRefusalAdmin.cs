using System.Security.Claims;
using System.Text.Json;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to see what was refused and who it was for, never what the customer sent.
public sealed record OfflineRefusalItem(
    string Site,
    Guid Id,
    string Kind,
    DateTimeOffset ReceivedAt,
    DateTimeOffset RefusedAt,
    int Status,
    string Title,
    string? Detail,
    string? Name,
    string? Email,
    string? Phone);

public sealed record OfflineRefusalPage(IReadOnlyList<OfflineRefusalItem> Items, string? Next);

// The refusal in full. Body is the request as the API received it (JSON, or one JSON string for text that was not JSON, or null when it
// could not be read): untrusted text, shown as text and never as markup. Errors are the 400's messages keyed by JSON path.
public sealed record OfflineRefusalDetail(
    string Site,
    Guid Id,
    string Kind,
    DateTimeOffset ReceivedAt,
    DateTimeOffset RefusedAt,
    int Status,
    string Title,
    string? Detail,
    string? Name,
    string? Email,
    string? Phone,
    IReadOnlyDictionary<string, string[]> Errors,
    JsonElement? Body,
    string? IdempotencyKey);

// The admin's view of the public writes the edge queued while the API was down and the API then refused (offline_refusals of each
// business site): a list over both sites, each read through its own context and merged in memory, never joined; one refusal's detail;
// and resolving it, which deletes the row and writes an audit row in one transaction. The route's site and id and every query value are
// untrusted. The row holds personal data (the request as sent): it is only here, and the audit row never has it.
public sealed class OfflineRefusalAdmin(IServiceProvider services, CoreDbContext core, AdminAudit audit)
{
    private const string NotFoundSentence = "There is no such refused request.";

    // The deepest body the detail shows as JSON; a deeper one is shown as its text.
    private const int MaxBodyDepth = 32;

    public async Task<IResult> ListAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = OfflineRefusalListQueryValidator.Validate(
            query["site"].ToString(),
            query["limit"].ToString(),
            query["before"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var rows = new List<(Site Site, OfflineRefusalItem Item)>();
        foreach (var site in BusinessSites.All.Where(site => parsed!.Site is null || parsed.Site == site))
        {
            var db = SiteDbContexts.For(services, site);
            foreach (var item in await ReadSiteAsync(db, parsed!, cancellationToken))
            {
                rows.Add((site, item));
            }
        }

        // The order every page and the cursor agree on: newest received first, then the site's name, then the id high to low. The id
        // is compared as its 32 lower-case hex digits, which is the byte order the database's uuid uses, never Guid's own order.
        var ordered = rows
            .OrderByDescending(row => row.Item.ReceivedAt)
            .ThenBy(row => row.Site.Schema(), StringComparer.Ordinal)
            .ThenByDescending(row => HexOf(row.Item.Id), StringComparer.Ordinal)
            .ToList();

        // Each site gave up to limit + 1 rows: more than limit here means a next page exists.
        var items = ordered.Take(parsed!.Limit).ToList();
        string? next = null;
        if (ordered.Count > parsed.Limit)
        {
            var last = items[^1];
            next = new OfflineRefusalCursor(last.Item.ReceivedAt, last.Site, last.Item.Id).Encode();
        }

        return Results.Json(new OfflineRefusalPage([.. items.Select(row => row.Item)], next));
    }

    public async Task<IResult> GetAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var parsedId))
        {
            return NotFound();
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var row = await db.OfflineRefusals.AsNoTracking().Where(r => r.Id == parsedId).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return NotFound();
        }

        return Results.Json(new OfflineRefusalDetail(
            parsedSite.Schema(),
            row.Id,
            row.Kind,
            row.ReceivedAt,
            row.RefusedAt,
            row.Status,
            row.Title,
            row.Detail,
            row.Name,
            row.Email,
            row.Phone,
            ErrorsOf(row.Errors),
            BodyOf(row.Body),
            row.IdempotencyKey));
    }

    // Resolves a refusal: the admin has dealt with the customer, so the row goes. The delete and the audit row are one transaction across
    // the site's schema and core. The audit row says the kind and the status and nothing the customer sent.
    public async Task<IResult> ResolveAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var parsedId))
        {
            return NotFound();
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var resolved = false;
        await BusinessTransaction.ExecuteAsync(
            db,
            core,
            async token =>
            {
                // The row is read and deleted in one statement's reach: a second admin's delete of the same row finds nothing.
                var row = await db.OfflineRefusals
                    .AsNoTracking()
                    .Where(r => r.Id == parsedId)
                    .Select(r => new { r.Kind, r.Status })
                    .SingleOrDefaultAsync(token);
                if (row is null || await db.OfflineRefusals.Where(r => r.Id == parsedId).ExecuteDeleteAsync(token) == 0)
                {
                    return;
                }

                await audit.WriteForSiteAsync(
                    parsedSite,
                    AuditActions.OfflineRefusalResolve,
                    AuditActions.OfflineRefusalEntity,
                    parsedId.ToString("D"),
                    actor,
                    ip,
                    new { kind = row.Kind, status = row.Status },
                    token);
                resolved = true;
            },
            cancellationToken);

        return resolved ? Results.NoContent() : NotFound();
    }

    // The query of one site. Up to limit + 1 rows, so the caller can tell whether another page exists.
    private static async Task<List<OfflineRefusalItem>> ReadSiteAsync(
        BusinessDbContext db,
        OfflineRefusalListQuery query,
        CancellationToken cancellationToken)
    {
        var all = db.OfflineRefusals.AsNoTracking();
        var site = db.Site.Schema();
        var found = new List<OfflineRefusalRow>();

        if (query.Before is not { } cursor)
        {
            found.AddRange(await TopAsync(all, query.Limit, cancellationToken));
        }
        else
        {
            // Strictly after the cursor row in (received at desc, site asc, id desc). At the cursor's own time, a site that sorts
            // before the cursor's comes before its row, one that sorts after it comes after, and the cursor's own site goes by id.
            var at = cursor.ReceivedAt;
            var order = string.CompareOrdinal(site, cursor.Site.Schema());
            found.AddRange(await TopAsync(order > 0 ? all.Where(r => r.ReceivedAt <= at) : all.Where(r => r.ReceivedAt < at), query.Limit, cancellationToken));
            if (order == 0)
            {
                // The ids are compared in memory, as the merge compares them (the uuid's bytes, as hex), so the two never disagree.
                var cursorHex = HexOf(cursor.Id);
                var ties = await Rows(all.Where(r => r.ReceivedAt == at)).ToListAsync(cancellationToken);
                found.AddRange(ties.Where(row => string.CompareOrdinal(HexOf(row.Id), cursorHex) < 0));
            }
        }

        return
        [
            .. found
                .OrderByDescending(row => row.ReceivedAt)
                .ThenByDescending(row => HexOf(row.Id), StringComparer.Ordinal)
                .Take(query.Limit + 1)
                .Select(row => new OfflineRefusalItem(
                    site,
                    row.Id,
                    row.Kind,
                    row.ReceivedAt,
                    row.RefusedAt,
                    row.Status,
                    row.Title,
                    row.Detail,
                    row.Name,
                    row.Email,
                    row.Phone)),
        ];
    }

    private static Task<List<OfflineRefusalRow>> TopAsync(IQueryable<Data.Entities.OfflineRefusal> rows, int limit, CancellationToken cancellationToken) =>
        Rows(rows.OrderByDescending(row => row.ReceivedAt).ThenByDescending(row => row.Id).Take(limit + 1)).ToListAsync(cancellationToken);

    // Only the columns of the list: never the body.
    private static IQueryable<OfflineRefusalRow> Rows(IQueryable<Data.Entities.OfflineRefusal> rows) =>
        rows.Select(r => new OfflineRefusalRow(r.Id, r.Kind, r.ReceivedAt, r.RefusedAt, r.Status, r.Title, r.Detail, r.Name, r.Email, r.Phone));

    private static string HexOf(Guid id) => id.ToString("N");

    private static bool TryRoute(string site, string id, out Site parsedSite, out Guid parsedId)
    {
        parsedId = default;

        // A hyphenated GUID and nothing else: no braces, no spaces, no digits only.
        return BusinessSites.TryParse(site, out parsedSite)
            && id.Length == 36
            && Guid.TryParseExact(id, "D", out parsedId);
    }

    private static IReadOnlyDictionary<string, string[]> ErrorsOf(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? [];
        }
        catch (JsonException)
        {
            return new Dictionary<string, string[]>();
        }
    }

    // The stored body as the JSON value it is, for a page to show as text. It is the answer's member, which the serializer reads to 64 levels
    // with the answer's own around it, so a body nested deeper than MaxBodyDepth (the text was stored as the edge sent it, and JSON allows
    // 64) is given as one string of its own text: what the customer sent can always be read, and no body can make the answer a 500.
    private static JsonElement? BodyOf(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxBodyDepth });
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(json);
        }
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private sealed record OfflineRefusalRow(
        Guid Id,
        string Kind,
        DateTimeOffset ReceivedAt,
        DateTimeOffset RefusedAt,
        int Status,
        string Title,
        string? Detail,
        string? Name,
        string? Email,
        string? Phone);
}
