using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One page and one metric of one site: the 75th percentile of the stored values and the number of samples it is read from.
public sealed record VitalPerformance(string Site, string Path, string Metric, decimal P75, int Samples);

// One route of the API: the milliseconds at the median and at the 95th percentile, the requests and the ones that were a 5xx.
public sealed record ApiPerformance(string Method, string Route, decimal P50, decimal P95, int Count, int Errors5xx);

// `Sparse` is the number of (site, path, metric) groups left out for having fewer than MinSamples samples. A list is cut at
// MaxRows groups, busiest first, and says so.
public sealed record PerformanceAnswer(
    IReadOnlyList<VitalPerformance> Vitals,
    int Sparse,
    bool VitalsTruncated,
    IReadOnlyList<ApiPerformance> Api,
    bool ApiTruncated);

// The admin's read of the performance: the web vitals the browsers reported (core.web_vitals) and the API's own request
// durations (core.request_metrics). Read-only. The window is the visits' (Chicago days, at most the retention), checked in Core
// before any instant is built from it. A request metric has no site (it is the API's route template), so the site filter
// narrows the vitals only. The two reads run in one snapshot, so the page is of one moment.
public sealed class PerformanceAdmin(CoreDbContext core)
{
    // A p75 of fewer samples than this says little, so a group below it is counted, not listed.
    internal const int MinSamples = 5;

    // The most groups of each list. Page paths come from the browsers, so their number is not bounded by anything but this.
    internal const int MaxRows = 200;

    private sealed class VitalRow
    {
        public string Site { get; set; } = "";

        public string Path { get; set; } = "";

        public string Metric { get; set; } = "";

        public decimal P75 { get; set; }

        public int Samples { get; set; }
    }

    private sealed class ApiRow
    {
        public string Method { get; set; } = "";

        public string Route { get; set; } = "";

        public decimal P50 { get; set; }

        public decimal P95 { get; set; }

        public int Count { get; set; }

        public int Errors5xx { get; set; }
    }

    public async Task<IResult> PerformanceAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = VisitsQueryValidator.Validate(query["site"].ToString(), query["from"].ToString(), query["to"].ToString(), out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var answer = await ReadSnapshot.ExecuteAsync(core, token => ReadAsync(parsed!, token), cancellationToken);
        return Results.Json(answer);
    }

    private async Task<PerformanceAnswer> ReadAsync(VisitsQuery query, CancellationToken cancellationToken)
    {
        // From the first Chicago midnight to the one after the last day: the dates are inside 2000 to 2099, so the day
        // after the last is always a date.
        var from = BusinessTime.StartOfDay(query.From);
        var until = BusinessTime.StartOfDay(query.To.AddDays(1));
        var siteText = query.Site?.Schema();
        const int fetch = MaxRows + 1;
        const int minSamples = MinSamples;

        // percentile_cont interpolates between the two nearest samples, as the definition of a percentile does. It works in double
        // precision, so each figure is rounded once, half away from zero, to the places the column stores. Ties in the busiest-first
        // order are broken bytewise, so the cut never depends on the database's collation.
        var vitals = await core.Database
            .SqlQuery<VitalRow>(
                $"""
                SELECT site AS "Site", path AS "Path", metric AS "Metric",
                       round((percentile_cont(0.75) WITHIN GROUP (ORDER BY value))::numeric, 3) AS "P75",
                       count(*)::int AS "Samples"
                FROM core.web_vitals
                WHERE at >= {from} AND at < {until} AND ({siteText}::text IS NULL OR site = {siteText}::text)
                GROUP BY site, path, metric
                HAVING count(*) >= {minSamples}
                ORDER BY count(*) DESC, site COLLATE "C", path COLLATE "C", metric COLLATE "C"
                LIMIT {fetch}
                """)
            .ToListAsync(cancellationToken);

        var sparse = await core.Database
            .SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value"
                FROM (
                    SELECT 1
                    FROM core.web_vitals
                    WHERE at >= {from} AND at < {until} AND ({siteText}::text IS NULL OR site = {siteText}::text)
                    GROUP BY site, path, metric
                    HAVING count(*) < {minSamples}
                ) AS few
                """)
            .SingleAsync(cancellationToken);

        var api = await core.Database
            .SqlQuery<ApiRow>(
                $"""
                SELECT method AS "Method", route AS "Route",
                       round((percentile_cont(0.5) WITHIN GROUP (ORDER BY duration_ms))::numeric, 2) AS "P50",
                       round((percentile_cont(0.95) WITHIN GROUP (ORDER BY duration_ms))::numeric, 2) AS "P95",
                       count(*)::int AS "Count",
                       (count(*) FILTER (WHERE status >= 500))::int AS "Errors5xx"
                FROM core.request_metrics
                WHERE at >= {from} AND at < {until}
                GROUP BY method, route
                ORDER BY count(*) DESC, route COLLATE "C", method COLLATE "C"
                LIMIT {fetch}
                """)
            .ToListAsync(cancellationToken);

        return new PerformanceAnswer(
            [.. vitals.Take(MaxRows).Select(row => new VitalPerformance(row.Site, row.Path, row.Metric, row.P75, row.Samples))],
            sparse,
            vitals.Count > MaxRows,
            [.. api.Take(MaxRows).Select(row => new ApiPerformance(row.Method, row.Route, row.P50, row.P95, row.Count, row.Errors5xx))],
            api.Count > MaxRows);
    }
}
