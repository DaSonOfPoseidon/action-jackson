using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find a request, never its notes or its details.
public sealed record ConsultationListItem(
    string Site,
    string RequestNumber,
    string Name,
    string Email,
    string? Phone,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record ConsultationPage(IReadOnlyList<ConsultationListItem> Items, string? Next);

// What the customer sent beyond their name and contact, as the form's labels. A value the contract no longer
// lists (or any value of a site with no option lists yet) is shown as it was stored.
public sealed record ConsultationDetailsView(
    string? SquareFootage,
    string? Isp,
    IReadOnlyList<string> CurrentIssues,
    IReadOnlyList<string> InterestedServices,
    string? InterestedPackage);

public sealed record ConsultationDetail(
    string Site,
    string RequestNumber,
    string Name,
    string Email,
    string? Phone,
    string Status,
    string? Message,
    string? AdminNotes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ConsultationDetailsView Details,
    IReadOnlyList<string> AllowedStatuses);

// The admin's view of consultation requests, across the business sites. A list reads every site it names, each
// through that site's own context and never in one query; every write names exactly one site, taken from the
// route and checked against the two business sites. The route's site and number and every query value are
// untrusted. The workflow lives in Core and is only asked here.
public sealed partial class ConsultationAdmin(IServiceProvider services, CoreDbContext core, AdminAudit audit, TimeProvider clock)
{
    private const string NotFoundSentence = "There is no such consultation request.";
    private const string ChangedSentence = "This request changed since you opened it; reload it.";
    private const string NothingSentence = "Nothing to change: the status and the notes are what they already were.";

    private static readonly JsonSerializerOptions StoredOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<IResult> ListAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = ConsultationListQueryValidator.Validate(
            query["site"].ToString(),
            query["status"].ToString(),
            query["q"].ToString(),
            query["limit"].ToString(),
            query["before"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var wanted = BusinessSites.All.Where(site => parsed!.Site is null || parsed.Site == site);
        var rows = new List<(Site Site, ConsultationListItem Item)>();
        foreach (var site in wanted)
        {
            var db = SiteDbContexts.For(services, site);
            foreach (var item in await ReadSiteAsync(db, parsed!, cancellationToken))
            {
                rows.Add((site, item));
            }
        }

        // The order every page and the cursor agree on: newest first, then the site's name, then the number
        // high to low (ordinal, so the database's collation never matters for digits).
        var ordered = rows
            .OrderByDescending(row => row.Item.CreatedAt)
            .ThenBy(row => row.Site.Schema(), StringComparer.Ordinal)
            .ThenByDescending(row => row.Item.RequestNumber, StringComparer.Ordinal)
            .ToList();

        // Each site gave up to limit + 1 rows: more than limit here means a next page exists.
        var items = ordered.Take(parsed!.Limit).ToList();
        string? next = null;
        if (ordered.Count > parsed.Limit)
        {
            var last = items[^1];
            next = new ConsultationCursor(last.Item.CreatedAt, last.Site, last.Item.RequestNumber).Encode();
        }

        return Results.Json(new ConsultationPage([.. items.Select(row => row.Item)], next));
    }

    public async Task<IResult> GetAsync(string site, string requestNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, requestNumber, out var parsedSite))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, requestNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> PatchAsync(string site, string requestNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, requestNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<ConsultationPatchInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = ConsultationPatchValidator.Validate(input, out var patch);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        // The check, the conditional write and the audit row are one transaction across this site's schema and
        // core: an audit row exists only for a change that was made.
        IResult? refusal = null;
        await BusinessTransaction.ExecuteAsync(
            db,
            core,
            async token =>
            {
                var current = await db.ConsultationRequests
                    .AsNoTracking()
                    .Where(row => row.RequestNumber == requestNumber)
                    .Select(row => new { row.Status, row.AdminNotes, row.UpdatedAt })
                    .SingleOrDefaultAsync(token);
                if (current is null)
                {
                    refusal = NotFound();
                    return;
                }

                // The version the admin saw, as the database holds it (timestamptz, so UTC, to the microsecond).
                var expectedAt = patch!.ExpectedUpdatedAt.ToUniversalTime();
                if (current.Status != patch.Expected || current.UpdatedAt != expectedAt)
                {
                    refusal = Conflict(ChangedSentence);
                    return;
                }

                var moves = patch.To is { } target && target != patch.Expected;
                if (moves && !ConsultationWorkflow.IsAllowed(patch.Expected, patch.To!.Value))
                {
                    refusal = Conflict($"A {Label(patch.Expected)} request can't move to {Label(patch.To.Value)}.");
                    return;
                }

                var notesChanged = patch.SetNotes && patch.Notes != current.AdminNotes;
                if (!moves && !notesChanged)
                {
                    refusal = Conflict(NothingSentence);
                    return;
                }

                // The write only lands while the request is still the one the admin saw (its status and its updated_at,
                // which every write moves): a second admin's save that got in between, a note over a note at the same
                // status included, leaves nothing to update here, and the row's lock makes the later one wait. A clock
                // that has not moved past the last write is stepped one microsecond on, so the version always changes.
                var to = patch.To ?? patch.Expected;
                var now = clock.GetUtcNow();
                if (now <= current.UpdatedAt)
                {
                    now = current.UpdatedAt.AddTicks(10);
                }

                var rows = await db.ConsultationRequests
                    .Where(row => row.RequestNumber == requestNumber && row.Status == patch.Expected && row.UpdatedAt == expectedAt)
                    .ExecuteUpdateAsync(
                        set =>
                        {
                            set.SetProperty(row => row.UpdatedAt, now);
                            if (moves)
                            {
                                set.SetProperty(row => row.Status, to);
                            }

                            if (patch.SetNotes)
                            {
                                set.SetProperty(row => row.AdminNotes, patch.Notes);
                            }
                        },
                        token);
                if (rows == 0)
                {
                    refusal = Conflict(ChangedSentence);
                    return;
                }

                // Who, what and which way: never the notes' text.
                await audit.WriteForSiteAsync(
                    parsedSite,
                    AuditActions.ConsultationUpdate,
                    AuditActions.ConsultationEntity,
                    requestNumber,
                    actor,
                    ip,
                    new { from = patch.Expected.ToString(), to = to.ToString(), notesChanged },
                    token);
            },
            cancellationToken);

        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, requestNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // The query of one site. Up to limit + 1 rows, so the caller can tell whether another page exists.
    private static async Task<List<ConsultationListItem>> ReadSiteAsync(
        BusinessDbContext db,
        ConsultationListQuery query,
        CancellationToken cancellationToken)
    {
        var rows = db.ConsultationRequests.AsNoTracking();

        if (query.Status is { } status)
        {
            rows = rows.Where(row => row.Status == status);
        }

        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{EscapeLike(text)}%";
            rows = rows.Where(row =>
                EF.Functions.ILike(row.Name, pattern, "\\")
                || EF.Functions.ILike(row.Email, pattern, "\\")
                || EF.Functions.ILike(row.RequestNumber, pattern, "\\"));
        }

        if (query.Before is { } cursor)
        {
            var at = cursor.CreatedAt;
            var number = cursor.RequestNumber;
            var order = string.CompareOrdinal(db.Site.Schema(), cursor.Site.Schema());

            // Strictly after the cursor row in (created at desc, site asc, number desc).
            rows = order switch
            {
                < 0 => rows.Where(row => row.CreatedAt < at),
                > 0 => rows.Where(row => row.CreatedAt <= at),
                _ => rows.Where(row => row.CreatedAt < at || (row.CreatedAt == at && row.RequestNumber.CompareTo(number) < 0)),
            };
        }

        var site = db.Site.Schema();
        var found = await rows
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.RequestNumber)
            .Take(query.Limit + 1)
            .Select(row => new { row.RequestNumber, row.Name, row.Email, row.Phone, row.Status, row.CreatedAt })
            .ToListAsync(cancellationToken);
        return
        [
            .. found.Select(row => new ConsultationListItem(
                site,
                row.RequestNumber,
                row.Name,
                row.Email,
                row.Phone,
                row.Status.ToString(),
                row.CreatedAt)),
        ];
    }

    private async Task<ConsultationDetail?> FindAsync(Site site, string requestNumber, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        var row = await db.ConsultationRequests
            .AsNoTracking()
            .Where(request => request.RequestNumber == requestNumber)
            .SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new ConsultationDetail(
                site.Schema(),
                row.RequestNumber,
                row.Name,
                row.Email,
                row.Phone,
                row.Status.ToString(),
                row.Message,
                row.AdminNotes,
                row.CreatedAt,
                row.UpdatedAt,
                ViewDetails(site, row.Details),
                [.. ConsultationWorkflow.AllowedFrom(row.Status).Select(allowed => allowed.ToString())]);
    }

    private static ConsultationDetailsView ViewDetails(Site site, string json)
    {
        StoredDetails stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredDetails>(json, StoredOptions) ?? new StoredDetails(null, null, null, null, null);
        }
        catch (JsonException)
        {
            stored = new StoredDetails(null, null, null, null, null);
        }

        var options = SiteOptions.Find(site)?.Consultation;
        return new ConsultationDetailsView(
            Labelled(options?.SquareFootage, stored.SquareFootage),
            stored.Isp,
            [.. (stored.CurrentIssues ?? []).Select(value => Labelled(options?.CurrentIssues, value)!)],
            [.. (stored.InterestedServices ?? []).Select(value => Labelled(options?.InterestedServices, value)!)],
            Labelled(options?.InterestedPackage, stored.InterestedPackage));
    }

    private static string? Labelled(IReadOnlyList<Option>? list, string? value) =>
        value is null ? null : list?.LabelOf(value) ?? value;

    private static bool TryRoute(string site, string requestNumber, out Site parsed) =>
        BusinessSites.TryParse(site, out parsed) && RequestNumberShape().IsMatch(requestNumber);

    // % _ and \ are the pattern characters of LIKE; the escape character is the backslash.
    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    // "ConsultationScheduled" as the admin's page says it: "consultation scheduled".
    private static string Label(ConsultationStatus status)
    {
        var text = new StringBuilder();
        foreach (var c in status.ToString())
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(text.Length == 0 ? c : char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);

    [GeneratedRegex(@"^[0-9]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RequestNumberShape();

    private sealed record StoredDetails(
        string? SquareFootage,
        string? Isp,
        List<string>? CurrentIssues,
        List<string>? InterestedServices,
        string? InterestedPackage);
}
