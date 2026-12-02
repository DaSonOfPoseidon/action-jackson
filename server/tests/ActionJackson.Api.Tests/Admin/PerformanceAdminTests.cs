using System.Net;
using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The admin's read of the performance: web vitals p75 and API latency p50 and p95. The classes of the collection share one
// database and the rows have no owner, so each test reads a year of its own, far ahead (which the retention never deletes), and
// finds its rows by a path or a route of its own.
[Collection(CatalogCollection.Name)]
public class PerformanceAdminTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private const string Performance = "/api/admin/telemetry/performance";

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static string Mark() => $"/m{Guid.NewGuid():N}";

    private static WebVital Vital(Site site, string path, string metric, decimal value, DateTimeOffset at) =>
        new() { Site = site, Path = path, Metric = metric, Value = value, At = at };

    private static RequestMetric Metric(string route, decimal ms, int status, DateTimeOffset at, string method = "GET") =>
        new() { Route = route, Method = method, DurationMs = ms, Status = (short)status, At = at };

    private async Task Seed(IEnumerable<WebVital> vitals, IEnumerable<RequestMetric>? metrics = null)
    {
        await using var core = database.Core();
        core.WebVitals.AddRange(vitals);
        core.RequestMetrics.AddRange(metrics ?? []);
        await core.SaveChangesAsync();
    }

    private static IEnumerable<WebVital> Series(Site site, string path, string metric, DateTimeOffset at, params decimal[] values) =>
        values.Select(value => Vital(site, path, metric, value, at));

    private static async Task<JsonElement> Read(AdminSession session, string from, string to, string? site = null)
    {
        var query = $"?from={from}&to={to}" + (site is null ? "" : $"&site={site}");
        using var response = await session.Get(Performance + query);
        return await Ok(response);
    }

    private static JsonElement[] VitalsOf(JsonElement answer, string path) =>
        [.. answer.GetProperty("vitals").EnumerateArray().Where(v => v.GetProperty("path").GetString() == path)];

    private static JsonElement[] ApiOf(JsonElement answer, string route) =>
        [.. answer.GetProperty("api").EnumerateArray().Where(v => v.GetProperty("route").GetString() == route)];

    // ---- who may read ----

    [DbFact]
    public async Task Signed_out_the_read_is_a_401()
    {
        var session = host.NewSession();

        using var response = await session.Get($"{Performance}?from=2050-01-01&to=2050-01-02");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DbFact]
    public async Task A_plain_admin_may_read_it_and_the_answer_is_never_cached()
    {
        var session = await SignedIn(AdminRoles.Admin);

        using var response = await session.Get($"{Performance}?from=2050-01-01&to=2050-01-02");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    // ---- validation ----

    [DbTheory]
    [InlineData("", "from", "to")]
    [InlineData("?from=2050-01-01", "to")]
    [InlineData("?from=2050-1-1&to=2050-01-01", "from")]
    [InlineData("?from=0001-01-01&to=0001-01-02", "from", "to")]
    [InlineData("?from=2050-01-01&to=9999-12-31", "to")]
    [InlineData("?from=2050-01-02&to=2050-01-01", "to")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=admin", "site")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=Lan", "site")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=lan&site=car", "site")]
    public async Task A_bad_query_is_a_400_keyed_by_the_parameter_never_a_500(string query, params string[] keys)
    {
        var session = await SignedIn();

        using var response = await session.Get(Performance + query);

        Assert.Equal(keys.Order(StringComparer.Ordinal), (await ErrorKeys(response)).Order(StringComparer.Ordinal));
    }

    // ---- the vitals ----

    [DbFact]
    public async Task With_no_rows_both_lists_are_empty_and_nothing_is_sparse_or_cut()
    {
        var session = await SignedIn();

        var answer = await Read(session, "2055-03-01", "2055-03-02");

        Assert.Empty(answer.GetProperty("vitals").EnumerateArray());
        Assert.Empty(answer.GetProperty("api").EnumerateArray());
        Assert.Equal(0, answer.GetProperty("sparse").GetInt32());
        Assert.False(answer.GetProperty("vitalsTruncated").GetBoolean());
        Assert.False(answer.GetProperty("apiTruncated").GetBoolean());
    }

    [DbFact]
    public async Task The_p75_is_interpolated_between_the_samples_like_percentile_cont()
    {
        var session = await SignedIn();
        var five = Mark();
        var six = Mark();
        var at = Utc(2056, 6, 10);
        // Five values: the 75th percentile is the 4th exactly. Six values: 3.75 of the way, 4000 + 0.75 * 1000.
        await Seed([
            .. Series(Site.Lan, five, "LCP", at, 5000, 1000, 3000, 2000, 4000),
            .. Series(Site.Lan, six, "LCP", at, 6000, 1000, 5000, 2000, 4000, 3000),
            .. Series(Site.Lan, five, "CLS", at, 0.05m, 0.01m, 0.03m, 0.02m, 0.04m),
        ]);

        var answer = await Read(session, "2056-06-10", "2056-06-10");

        var lcp = Assert.Single(VitalsOf(answer, five), v => v.GetProperty("metric").GetString() == "LCP");
        Assert.Equal(4000m, lcp.GetProperty("p75").GetDecimal());
        Assert.Equal(5, lcp.GetProperty("samples").GetInt32());
        Assert.Equal("lan", lcp.GetProperty("site").GetString());
        var cls = Assert.Single(VitalsOf(answer, five), v => v.GetProperty("metric").GetString() == "CLS");
        Assert.Equal(0.04m, cls.GetProperty("p75").GetDecimal());
        var interpolated = Assert.Single(VitalsOf(answer, six));
        Assert.Equal(4750m, interpolated.GetProperty("p75").GetDecimal());
        Assert.Equal(6, interpolated.GetProperty("samples").GetInt32());
    }

    [DbFact]
    public async Task A_group_with_fewer_than_five_samples_is_left_out_and_counted_as_sparse()
    {
        var session = await SignedIn();
        var few = Mark();
        var enough = Mark();
        var at = Utc(2057, 6, 10);
        await Seed([
            .. Series(Site.Car, few, "INP", at, 100, 200, 300, 400),
            .. Series(Site.Car, enough, "INP", at, 100, 200, 300, 400, 500),
            // The same path and metric on another site is a group of its own, with one sample.
            .. Series(Site.Dev, enough, "INP", at, 100),
        ]);

        var answer = await Read(session, "2057-06-10", "2057-06-10");

        Assert.Empty(VitalsOf(answer, few));
        var kept = Assert.Single(VitalsOf(answer, enough));
        Assert.Equal("car", kept.GetProperty("site").GetString());
        Assert.Equal(5, kept.GetProperty("samples").GetInt32());
        // Only this test seeds 2057, so the two groups of fewer than five are all there are.
        Assert.Equal(2, answer.GetProperty("sparse").GetInt32());
    }

    [DbFact]
    public async Task The_site_filter_narrows_the_vitals_and_never_the_api_rows()
    {
        var session = await SignedIn();
        var path = Mark();
        var route = Mark();
        var at = Utc(2058, 6, 10);
        await Seed(
            [
                .. Series(Site.Lan, path, "FCP", at, 1, 2, 3, 4, 5),
                .. Series(Site.Car, path, "FCP", at, 10, 20, 30, 40, 50),
            ],
            [Metric(route, 10, 200, at)]);

        var all = await Read(session, "2058-06-10", "2058-06-10");
        var car = await Read(session, "2058-06-10", "2058-06-10", "car");

        Assert.Equal(["car", "lan"], VitalsOf(all, path).Select(v => v.GetProperty("site").GetString()!).Order(StringComparer.Ordinal));
        var only = Assert.Single(VitalsOf(car, path));
        Assert.Equal(40m, only.GetProperty("p75").GetDecimal());
        Assert.Single(ApiOf(car, route));
    }

    [DbFact]
    public async Task The_window_is_chicago_days_and_a_sample_outside_it_is_not_counted()
    {
        var session = await SignedIn();
        var path = Mark();
        // January: Chicago is UTC-6, so 05:59:59Z on the 2nd is the 1st's last second and 06:00:00Z on the 3rd is the 3rd's first.
        await Seed([
            Vital(Site.Main, path, "TTFB", 1, new DateTimeOffset(2059, 1, 2, 5, 59, 59, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 2, new DateTimeOffset(2059, 1, 2, 6, 0, 0, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 3, new DateTimeOffset(2059, 1, 3, 5, 59, 59, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 4, new DateTimeOffset(2059, 1, 3, 6, 0, 0, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 5, new DateTimeOffset(2059, 1, 2, 12, 0, 0, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 6, new DateTimeOffset(2059, 1, 2, 13, 0, 0, TimeSpan.Zero)),
            Vital(Site.Main, path, "TTFB", 7, new DateTimeOffset(2059, 1, 2, 14, 0, 0, TimeSpan.Zero)),
        ]);

        var answer = await Read(session, "2059-01-02", "2059-01-02");

        // The 2nd in Chicago holds the values 2, 3, 5, 6 and 7 and not 1 or 4: five samples, and p75 of 2 3 5 6 7 is 6.
        var row = Assert.Single(VitalsOf(answer, path));
        Assert.Equal(5, row.GetProperty("samples").GetInt32());
        Assert.Equal(6m, row.GetProperty("p75").GetDecimal());
    }

    [DbFact]
    public async Task The_list_is_cut_at_200_groups_busiest_first_and_says_so()
    {
        var session = await SignedIn();
        var at = Utc(2060, 6, 10);
        var vitals = new List<WebVital>();
        for (var page = 0; page < 201; page++)
        {
            // The first path has the most samples, so it is in the 200 whatever the tie-break.
            var samples = page == 0 ? 6 : 5;
            vitals.AddRange(Series(Site.Dev, $"/cut/{page:D3}", "LCP", at, [.. Enumerable.Repeat(100m, samples)]));
        }

        await Seed(vitals);

        var answer = await Read(session, "2060-06-10", "2060-06-10");

        Assert.Equal(200, answer.GetProperty("vitals").GetArrayLength());
        Assert.True(answer.GetProperty("vitalsTruncated").GetBoolean());
        // Busiest first, then by path bytewise: the 200th is /cut/199, and /cut/200 is the one cut.
        Assert.Equal("/cut/000", answer.GetProperty("vitals")[0].GetProperty("path").GetString());
        Assert.Equal("/cut/199", answer.GetProperty("vitals")[199].GetProperty("path").GetString());
    }

    // ---- the API latency ----

    [DbFact]
    public async Task The_api_latency_is_p50_and_p95_per_method_and_route_with_the_5xx_count()
    {
        var session = await SignedIn();
        var route = Mark();
        var at = Utc(2061, 6, 10);
        await Seed([], [
            Metric(route, 50, 200, at),
            Metric(route, 10, 200, at),
            Metric(route, 40, 500, at),
            Metric(route, 20, 404, at),
            Metric(route, 30, 503, at),
            Metric(route, 5, 200, at, "POST"),
        ]);

        var answer = await Read(session, "2061-06-10", "2061-06-10");

        var rows = ApiOf(answer, route);
        Assert.Equal(["GET", "POST"], rows.Select(r => r.GetProperty("method").GetString()!).Order(StringComparer.Ordinal));
        var get = rows.Single(r => r.GetProperty("method").GetString() == "GET");
        // 10 20 30 40 50: the median is 30 and the 95th percentile is 3.8 of the way, 40 + 0.8 * 10.
        Assert.Equal(30m, get.GetProperty("p50").GetDecimal());
        Assert.Equal(48m, get.GetProperty("p95").GetDecimal());
        Assert.Equal(5, get.GetProperty("count").GetInt32());
        Assert.Equal(2, get.GetProperty("errors5xx").GetInt32());
        var post = rows.Single(r => r.GetProperty("method").GetString() == "POST");
        Assert.Equal(5m, post.GetProperty("p50").GetDecimal());
        Assert.Equal(5m, post.GetProperty("p95").GetDecimal());
        Assert.Equal(1, post.GetProperty("count").GetInt32());
        Assert.Equal(0, post.GetProperty("errors5xx").GetInt32());
    }

    [DbFact]
    public async Task One_request_is_one_route_with_its_own_numbers()
    {
        var session = await SignedIn();
        var route = Mark();
        await Seed([], [Metric(route, 12.34m, 200, Utc(2062, 6, 10))]);

        var answer = await Read(session, "2062-06-10", "2062-06-10");

        var row = Assert.Single(ApiOf(answer, route));
        Assert.Equal(12.34m, row.GetProperty("p50").GetDecimal());
        Assert.Equal(12.34m, row.GetProperty("p95").GetDecimal());
    }

    [DbFact]
    public async Task A_request_outside_the_days_is_not_counted_in_the_api_rows()
    {
        var session = await SignedIn();
        var route = Mark();
        await Seed([], [
            Metric(route, 10, 200, new DateTimeOffset(2063, 1, 2, 5, 59, 59, TimeSpan.Zero)),
            Metric(route, 20, 200, new DateTimeOffset(2063, 1, 2, 6, 0, 0, TimeSpan.Zero)),
            Metric(route, 30, 200, new DateTimeOffset(2063, 1, 3, 6, 0, 0, TimeSpan.Zero)),
        ]);

        var answer = await Read(session, "2063-01-02", "2063-01-02");

        var row = Assert.Single(ApiOf(answer, route));
        Assert.Equal(1, row.GetProperty("count").GetInt32());
        Assert.Equal(20m, row.GetProperty("p50").GetDecimal());
    }

    [DbFact]
    public async Task The_api_list_is_cut_at_200_routes_busiest_first_and_says_so()
    {
        var session = await SignedIn();
        var at = Utc(2064, 6, 10);
        var metrics = new List<RequestMetric>();
        for (var route = 0; route < 201; route++)
        {
            metrics.Add(Metric($"/cut/{route:D3}", 10, 200, at));
        }

        metrics.Add(Metric("/cut/busiest", 10, 200, at));
        metrics.Add(Metric("/cut/busiest", 10, 200, at));
        await Seed([], metrics);

        var answer = await Read(session, "2064-06-10", "2064-06-10");

        Assert.Equal(200, answer.GetProperty("api").GetArrayLength());
        Assert.True(answer.GetProperty("apiTruncated").GetBoolean());
        Assert.Equal("/cut/busiest", answer.GetProperty("api")[0].GetProperty("route").GetString());
    }
}
