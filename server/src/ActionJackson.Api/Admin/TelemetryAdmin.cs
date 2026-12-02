using System.Globalization;
using System.Text.RegularExpressions;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

public sealed record VisitDay(string Date, int Views);

public sealed record VisitPage(string Site, string Path, int Views);

public sealed record VisitReferrer(string Host, int Views);

public sealed record VisitCountry(string Country, int Views);

public sealed record VisitDevice(string DeviceClass, int Views);

public sealed record VisitsAnswer(
    int Total,
    int Direct,
    IReadOnlyList<VisitDay> Days,
    IReadOnlyList<VisitPage> Pages,
    IReadOnlyList<VisitReferrer> Referrers,
    IReadOnlyList<VisitCountry> Countries,
    IReadOnlyList<VisitDevice> Devices);

// One row of the error list: enough to find a group of errors, never its stack or its user agent.
public sealed record ErrorItem(
    string Source,
    long Id,
    string? Site,
    string Type,
    string Message,
    int Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string PathOrUrl);

public sealed record ErrorPage(IReadOnlyList<ErrorItem> Items, string? Next);

public sealed record ErrorDetail(
    string Source,
    long Id,
    string? Site,
    string Fingerprint,
    string Type,
    string Message,
    string Stack,
    string? UserAgent,
    int Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string PathOrUrl);

// The admin's reads of the telemetry (core.page_views, core.client_errors, core.server_errors). Read-only: nothing here
// writes a row or an audit row. Every query value and route value is untrusted and checked in Core before any window,
// cursor or id is built from it. The visits page is built from several queries, so they run in one snapshot.
public sealed partial class TelemetryAdmin(CoreDbContext core)
{
    private const string NotFoundSentence = "There is no such error.";

    // The most rows of the top lists, and the characters of an error's message in the list.
    private const int TopCount = 20;
    private const int ListMessageLength = 200;

    private sealed class DayCount
    {
        public DateOnly Day { get; set; }

        public int Views { get; set; }
    }

    // What the list reads of a row of either table, before the two are merged.
    private sealed record Row(
        ErrorSource Source,
        long Id,
        Site? Site,
        string Type,
        string Message,
        int Count,
        DateTimeOffset FirstSeen,
        DateTimeOffset LastSeen,
        string PathOrUrl);

    public async Task<IResult> VisitsAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = VisitsQueryValidator.Validate(query["site"].ToString(), query["from"].ToString(), query["to"].ToString(), out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var answer = await ReadSnapshot.ExecuteAsync(core, token => ReadVisitsAsync(parsed!, token), cancellationToken);
        return Results.Json(answer);
    }

    private async Task<VisitsAnswer> ReadVisitsAsync(VisitsQuery query, CancellationToken cancellationToken)
    {
        // From the first Chicago midnight to the one after the last day: the dates are inside 2000 to 2099, so the day
        // after the last is always a date, and the window is never built from an unchecked one.
        var from = BusinessTime.StartOfDay(query.From);
        var until = BusinessTime.StartOfDay(query.To.AddDays(1));
        var site = query.Site;
        var siteText = site?.Schema();

        var rows = core.PageViews.AsNoTracking().Where(view => view.At >= from && view.At < until);
        if (site is { } only)
        {
            rows = rows.Where(view => view.Site == only);
        }

        var total = await rows.CountAsync(cancellationToken);
        var direct = await rows.CountAsync(view => view.ReferrerHost == null, cancellationToken);

        // The day is the Chicago day the database says it is, so a change of clocks needs no arithmetic here.
        var perDay = await core.Database
            .SqlQuery<DayCount>(
                $"""
                SELECT (at AT TIME ZONE {BusinessTime.ZoneId})::date AS "Day", count(*)::int AS "Views"
                FROM core.page_views
                WHERE at >= {from} AND at < {until} AND ({siteText}::text IS NULL OR site = {siteText}::text)
                GROUP BY 1
                """)
            .ToListAsync(cancellationToken);
        var counts = perDay.ToDictionary(day => day.Day, day => day.Views);
        var days = new List<VisitDay>();
        for (var date = query.From; date <= query.To; date = date.AddDays(1))
        {
            days.Add(new VisitDay(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), counts.GetValueOrDefault(date)));
        }

        // Ties are broken by the names, bytewise, so the cut at twenty never depends on the database's collation.
        var pages = await rows
            .GroupBy(view => new { view.Site, view.Path })
            .Select(group => new { group.Key.Site, group.Key.Path, Views = group.Count() })
            .OrderByDescending(page => page.Views)
            .ThenBy(page => page.Site)
            .ThenBy(page => EF.Functions.Collate(page.Path, "C"))
            .Take(TopCount)
            .ToListAsync(cancellationToken);

        var referrers = await rows
            .Where(view => view.ReferrerHost != null)
            .GroupBy(view => view.ReferrerHost!)
            .Select(group => new { Host = group.Key, Views = group.Count() })
            .OrderByDescending(referrer => referrer.Views)
            .ThenBy(referrer => EF.Functions.Collate(referrer.Host, "C"))
            .Take(TopCount)
            .ToListAsync(cancellationToken);

        var countries = await rows
            .GroupBy(view => view.Country)
            .Select(group => new { Country = group.Key, Views = group.Count() })
            .ToListAsync(cancellationToken);

        var devices = await rows
            .GroupBy(view => view.DeviceClass)
            .Select(group => new { DeviceClass = group.Key, Views = group.Count() })
            .ToListAsync(cancellationToken);

        return new VisitsAnswer(
            total,
            direct,
            days,
            [.. pages.Select(page => new VisitPage(page.Site.Schema(), page.Path, page.Views))],
            [.. referrers.Select(referrer => new VisitReferrer(referrer.Host, referrer.Views))],
            [
                .. countries
                    .Select(country => new VisitCountry(country.Country ?? "unknown", country.Views))
                    .OrderByDescending(country => country.Views)
                    .ThenBy(country => country.Country, StringComparer.Ordinal),
            ],
            [
                .. devices
                    .Select(device => new VisitDevice(device.DeviceClass, device.Views))
                    .OrderByDescending(device => device.Views)
                    .ThenBy(device => device.DeviceClass, StringComparer.Ordinal),
            ]);
    }

    public async Task<IResult> ErrorsAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        var errors = ErrorListQueryValidator.Validate(
            query["source"].ToString(),
            query["site"].ToString(),
            query["q"].ToString(),
            query["limit"].ToString(),
            query["before"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        // Both tables in one snapshot, so a group that is counted again between the two reads is on the page once.
        var rows = await ReadSnapshot.ExecuteAsync(core, token => ReadErrorsAsync(parsed!, token), cancellationToken);

        // The order every page and the cursor agree on: last seen newest first, then the source's name, then the id high to low.
        var ordered = rows
            .OrderByDescending(row => row.LastSeen)
            .ThenBy(row => row.Source.ToString(), StringComparer.Ordinal)
            .ThenByDescending(row => row.Id)
            .ToList();

        // Each table gave up to limit + 1 rows: more than limit here means a next page exists.
        var items = ordered.Take(parsed!.Limit).ToList();
        string? next = null;
        if (ordered.Count > parsed.Limit)
        {
            var last = items[^1];
            next = new ErrorCursor(last.LastSeen, last.Source, last.Id).Encode();
        }

        return Results.Json(new ErrorPage(
            [
                .. items.Select(row => new ErrorItem(
                    row.Source.ToString(),
                    row.Id,
                    row.Site?.Schema(),
                    row.Type,
                    Cut(row.Message, ListMessageLength),
                    row.Count,
                    row.FirstSeen,
                    row.LastSeen,
                    row.PathOrUrl)),
            ],
            next));
    }

    private async Task<List<Row>> ReadErrorsAsync(ErrorListQuery query, CancellationToken cancellationToken)
    {
        var rows = new List<Row>();

        // The tables are the sources: server_errors holds the API's, client_errors the browsers'.
        if (query.Source is null or ErrorSource.Api)
        {
            var found = await Narrow(core.ServerErrors.AsNoTracking(), ErrorSource.Api, query)
                .Select(row => new { row.Id, row.Site, row.Type, row.Message, row.Count, row.FirstSeen, row.LastSeen, row.Path })
                .ToListAsync(cancellationToken);
            rows.AddRange(found.Select(row => new Row(
                ErrorSource.Api, row.Id, row.Site, row.Type, row.Message, row.Count, row.FirstSeen, row.LastSeen, row.Path)));
        }

        if (query.Source is null or ErrorSource.Browser)
        {
            var found = await Narrow(core.ClientErrors.AsNoTracking(), ErrorSource.Browser, query)
                .Select(row => new { row.Id, row.Site, row.Type, row.Message, row.Count, row.FirstSeen, row.LastSeen, row.Url })
                .ToListAsync(cancellationToken);
            rows.AddRange(found.Select(row => new Row(
                ErrorSource.Browser, row.Id, row.Site, row.Type, row.Message, row.Count, row.FirstSeen, row.LastSeen, row.Url)));
        }

        return rows;
    }

    // One table's rows for the query: filtered, after the cursor, newest first, and at most limit + 1 of them.
    private static IQueryable<T> Narrow<T>(IQueryable<T> rows, ErrorSource source, ErrorListQuery query)
        where T : ErrorRecord
    {
        if (query.Site is { } site)
        {
            rows = rows.Where(row => row.Site == site);
        }

        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            rows = rows.Where(row => EF.Functions.ILike(row.Message, pattern, "\\") || EF.Functions.ILike(row.Type, pattern, "\\"));
        }

        if (query.Before is { } cursor)
        {
            var at = cursor.LastSeen;
            var id = cursor.Id;
            var order = string.CompareOrdinal(source.ToString(), cursor.Source.ToString());

            // Strictly after the cursor row in (last seen desc, source asc, id desc).
            rows = order switch
            {
                < 0 => rows.Where(row => row.LastSeen < at),
                > 0 => rows.Where(row => row.LastSeen <= at),
                _ => rows.Where(row => row.LastSeen < at || (row.LastSeen == at && row.Id < id)),
            };
        }

        return rows
            .OrderByDescending(row => row.LastSeen)
            .ThenByDescending(row => row.Id)
            .Take(query.Limit + 1);
    }

    public async Task<IResult> ErrorAsync(string source, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || !IdShape().IsMatch(id)
            || number < 1)
        {
            return NotFound();
        }

        // The route's source is exactly "api" or "browser": the two tables number their rows apart.
        if (source == "api")
        {
            var row = await core.ServerErrors
                .AsNoTracking()
                .Where(error => error.Id == number)
                .Select(error => new
                {
                    error.Id,
                    error.Site,
                    error.Fingerprint,
                    error.Type,
                    error.Message,
                    error.Stack,
                    error.UserAgent,
                    error.Count,
                    error.FirstSeen,
                    error.LastSeen,
                    Where = error.Path,
                })
                .SingleOrDefaultAsync(cancellationToken);
            return row is null
                ? NotFound()
                : Results.Json(new ErrorDetail(
                    nameof(ErrorSource.Api),
                    row.Id,
                    row.Site?.Schema(),
                    row.Fingerprint,
                    row.Type,
                    row.Message,
                    row.Stack,
                    row.UserAgent,
                    row.Count,
                    row.FirstSeen,
                    row.LastSeen,
                    row.Where));
        }

        if (source == "browser")
        {
            var row = await core.ClientErrors
                .AsNoTracking()
                .Where(error => error.Id == number)
                .Select(error => new
                {
                    error.Id,
                    error.Site,
                    error.Fingerprint,
                    error.Type,
                    error.Message,
                    error.Stack,
                    error.UserAgent,
                    error.Count,
                    error.FirstSeen,
                    error.LastSeen,
                    Where = error.Url,
                })
                .SingleOrDefaultAsync(cancellationToken);
            return row is null
                ? NotFound()
                : Results.Json(new ErrorDetail(
                    nameof(ErrorSource.Browser),
                    row.Id,
                    row.Site?.Schema(),
                    row.Fingerprint,
                    row.Type,
                    row.Message,
                    row.Stack,
                    row.UserAgent,
                    row.Count,
                    row.FirstSeen,
                    row.LastSeen,
                    row.Where));
        }

        return NotFound();
    }

    // At most `max` characters, never between the two halves of a surrogate pair.
    private static string Cut(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return char.IsHighSurrogate(text[max - 1]) ? text[..(max - 1)] : text[..max];
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    // A positive whole number of at most 18 digits, no sign, no leading zero.
    [GeneratedRegex(@"^[1-9][0-9]{0,17}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();
}
