using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The admin's reads of the telemetry: the visits of the public sites and the errors the API and the browsers reported.
// The classes of the collection share one database, and the page views have no owner to tell them apart, so each test
// reads a window of dates of its own (a year of its own, far ahead, which the retention never deletes) and each error
// test finds its rows by a mark of its own in the message.
[Collection(CatalogCollection.Name)]
public class TelemetryAdminTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private const string Visits = "/api/admin/telemetry/visits";
    private const string Errors = "/api/admin/telemetry/errors";

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 12, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, TimeSpan.Zero);

    private static PageView View(
        Site site,
        string path,
        DateTimeOffset at,
        string? referrer = null,
        string? country = null,
        string device = "desktop") =>
        new() { Site = site, Path = path, At = at, ReferrerHost = referrer, Country = country, DeviceClass = device };

    private async Task Seed(IEnumerable<PageView> views)
    {
        await using var core = database.Core();
        core.PageViews.AddRange(views);
        await core.SaveChangesAsync();
    }

    private Task Seed(params PageView[] views) => Seed(views.AsEnumerable());

    private async Task<JsonElement> ReadVisits(AdminSession session, string from, string to, string? site = null)
    {
        var query = $"?from={from}&to={to}" + (site is null ? "" : $"&site={site}");
        using var response = await session.Get(Visits + query);
        return await Ok(response);
    }

    private static string Mark() => $"m{Guid.NewGuid():N}";

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static (string Site, string Path, int Views)[] Pages(JsonElement answer) =>
        [.. answer.GetProperty("pages").EnumerateArray().Select(p =>
            (p.GetProperty("site").GetString()!, p.GetProperty("path").GetString()!, p.GetProperty("views").GetInt32()))];

    private static (string Name, int Views)[] Counted(JsonElement answer, string array, string name) =>
        [.. answer.GetProperty(array).EnumerateArray().Select(p => (p.GetProperty(name).GetString()!, p.GetProperty("views").GetInt32()))];

    // ---- who may read ----

    [DbFact]
    public async Task Signed_out_every_telemetry_read_is_a_401()
    {
        var session = host.NewSession();

        foreach (var path in new[] { $"{Visits}?from=2050-01-01&to=2050-01-02", Errors, $"{Errors}/api/1" })
        {
            using var response = await session.Get(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [DbFact]
    public async Task A_plain_admin_may_read_both_and_the_answers_are_never_cached()
    {
        var session = await SignedIn(AdminRoles.Admin);

        using var visits = await session.Get($"{Visits}?from=2050-01-01&to=2050-01-02");
        using var errors = await session.Get(Errors);

        Assert.Equal(HttpStatusCode.OK, visits.StatusCode);
        Assert.Equal(HttpStatusCode.OK, errors.StatusCode);
        Assert.Contains("no-store", visits.Headers.CacheControl!.ToString());
        Assert.Contains("no-store", errors.Headers.CacheControl!.ToString());
    }

    // ---- the visits: validation ----

    [DbTheory]
    [InlineData("", "from", "to")]
    [InlineData("?from=2050-01-01", "to")]
    [InlineData("?to=2050-01-01", "from")]
    [InlineData("?from=2050-1-1&to=2050-01-01", "from")]
    [InlineData("?from=2050-01-01&to=2050-01-01T00:00", "to")]
    [InlineData("?from=0001-01-01&to=0001-01-02", "from", "to")]
    [InlineData("?from=2050-01-01&to=9999-12-31", "to")]
    [InlineData("?from=2050-01-02&to=2050-01-01", "to")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=admin", "site")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=Lan", "site")]
    [InlineData("?from=2050-01-01&to=2050-01-01&site=lan&site=car", "site")]
    public async Task A_bad_visits_query_is_a_400_keyed_by_the_parameter_never_a_500(string query, params string[] keys)
    {
        var session = await SignedIn();

        using var response = await session.Get(Visits + query);

        Assert.Equal(keys.Order(StringComparer.Ordinal), (await ErrorKeys(response)).Order(StringComparer.Ordinal));
    }

    [DbFact]
    public async Task A_range_of_183_days_after_the_first_is_valid_and_184_is_a_400()
    {
        var session = await SignedIn();

        var ok = await ReadVisits(session, "2051-01-01", "2051-07-03");
        using var tooLong = await session.Get($"{Visits}?from=2051-01-01&to=2051-07-04");

        // 2051-01-01 plus 183 days is 2051-07-03: 184 days in all, every one of them in the answer.
        Assert.Equal(184, ok.GetProperty("days").GetArrayLength());
        Assert.Equal(["to"], await ErrorKeys(tooLong));
    }

    // ---- the visits: the numbers ----

    [DbFact]
    public async Task With_no_views_every_day_is_there_with_zero_and_nothing_else()
    {
        var session = await SignedIn();

        var answer = await ReadVisits(session, "2052-02-27", "2052-03-02");

        Assert.Equal(0, answer.GetProperty("total").GetInt32());
        Assert.Equal(0, answer.GetProperty("direct").GetInt32());
        Assert.Equal(
            ["2052-02-27", "2052-02-28", "2052-02-29", "2052-03-01", "2052-03-02"],
            answer.GetProperty("days").EnumerateArray().Select(d => d.GetProperty("date").GetString()!));
        Assert.All(answer.GetProperty("days").EnumerateArray(), d => Assert.Equal(0, d.GetProperty("views").GetInt32()));
        Assert.Empty(answer.GetProperty("pages").EnumerateArray());
        Assert.Empty(answer.GetProperty("referrers").EnumerateArray());
        Assert.Empty(answer.GetProperty("countries").EnumerateArray());
        Assert.Empty(answer.GetProperty("devices").EnumerateArray());
    }

    [DbFact]
    public async Task A_one_day_range_is_one_day()
    {
        var session = await SignedIn();
        await Seed(View(Site.Lan, "/one", Utc(2053, 5, 5, 15)));

        var answer = await ReadVisits(session, "2053-05-05", "2053-05-05");

        Assert.Equal(1, answer.GetProperty("total").GetInt32());
        var days = answer.GetProperty("days");
        Assert.Equal(1, days.GetArrayLength());
        Assert.Equal("2053-05-05", days[0].GetProperty("date").GetString());
        Assert.Equal(1, days[0].GetProperty("views").GetInt32());
    }

    [DbFact]
    public async Task A_day_is_a_chicago_day_so_a_view_at_chicago_midnight_belongs_to_the_new_day()
    {
        var session = await SignedIn();

        // January: Chicago is UTC-6. 05:59:59Z on the 2nd is 23:59:59 on the 1st; 06:00:00Z is the 2nd's first second.
        // 05:59:59Z on the 3rd is the 2nd's last second, and 06:00:00Z on the 3rd is the 3rd's first, which is out.
        await Seed(
            View(Site.Main, "/a", Utc(2054, 1, 2, 5, 59, 59)),
            View(Site.Main, "/b", Utc(2054, 1, 2, 6, 0, 0)),
            View(Site.Main, "/c", Utc(2054, 1, 3, 5, 59, 59)),
            View(Site.Main, "/d", Utc(2054, 1, 3, 6, 0, 0)),
            View(Site.Main, "/e", Utc(2054, 1, 1, 5, 59, 59)));

        var answer = await ReadVisits(session, "2054-01-01", "2054-01-02");

        Assert.Equal(
            [("2054-01-01", 1), ("2054-01-02", 2)],
            answer.GetProperty("days").EnumerateArray().Select(d => (d.GetProperty("date").GetString()!, d.GetProperty("views").GetInt32())));
        Assert.Equal(3, answer.GetProperty("total").GetInt32());
        Assert.DoesNotContain(Pages(answer), page => page.Path is "/d" or "/e");
    }

    // The first date of a given year and month whose Chicago day is not 24 hours long, found from the zone, never assumed.
    private static DateOnly DayOfOffsetChange(int year, int month)
    {
        for (var day = 1; day <= DateTime.DaysInMonth(year, month); day++)
        {
            var date = new DateOnly(year, month, day);
            if (BusinessTime.StartOfDay(date.AddDays(1)) - BusinessTime.StartOfDay(date) != TimeSpan.FromHours(24))
            {
                return date;
            }
        }

        throw new InvalidOperationException("No offset change found.");
    }

    [DbFact]
    public async Task Days_stay_chicago_days_across_the_change_to_summer_time_and_back()
    {
        var session = await SignedIn();
        var spring = DayOfOffsetChange(2055, 3);
        var autumn = DayOfOffsetChange(2055, 11);
        var second = TimeSpan.TicksPerSecond;

        // The spring day is 23 hours long and the autumn one 25.
        var springStart = BusinessTime.StartOfDay(spring);
        var springEnd = BusinessTime.StartOfDay(spring.AddDays(1));
        var autumnStart = BusinessTime.StartOfDay(autumn);
        var autumnEnd = BusinessTime.StartOfDay(autumn.AddDays(1));
        Assert.Equal(TimeSpan.FromHours(23), springEnd - springStart);
        Assert.Equal(TimeSpan.FromHours(25), autumnEnd - autumnStart);

        await Seed(
            View(Site.Dev, "/before-spring", springStart.AddTicks(-second)),
            View(Site.Dev, "/spring-first", springStart),
            View(Site.Dev, "/spring-last", springEnd.AddTicks(-second)),
            View(Site.Dev, "/after-spring", springEnd),
            View(Site.Dev, "/autumn-first", autumnStart),
            View(Site.Dev, "/autumn-middle", autumnStart.AddHours(13)),
            View(Site.Dev, "/autumn-last", autumnEnd.AddTicks(-second)),
            View(Site.Dev, "/after-autumn", autumnEnd));

        var springDays = await ReadVisits(session, Day(spring.AddDays(-1)), Day(spring.AddDays(1)));
        var autumnDay = await ReadVisits(session, Day(autumn), Day(autumn));

        Assert.Equal(
            [1, 2, 1],
            springDays.GetProperty("days").EnumerateArray().Select(d => d.GetProperty("views").GetInt32()));
        Assert.Equal(3, autumnDay.GetProperty("total").GetInt32());
    }

    [DbFact]
    public async Task The_pages_referrers_countries_and_devices_are_counted_most_first()
    {
        var session = await SignedIn();
        var at = Utc(2056, 6, 10);
        await Seed(
            View(Site.Lan, "/", at, "search.example", "US", "desktop"),
            View(Site.Lan, "/", at.AddMinutes(1), "search.example", "US", "mobile"),
            View(Site.Lan, "/", at.AddMinutes(2), null, "CA", "mobile"),
            View(Site.Lan, "/about", at.AddMinutes(3), "news.example", null, "tablet"),
            View(Site.Car, "/", at.AddMinutes(4), null, null, "other"),
            View(Site.Main, "/", at.AddMinutes(5), "search.example", "US", "desktop"));

        var answer = await ReadVisits(session, "2056-06-10", "2056-06-10");

        Assert.Equal(6, answer.GetProperty("total").GetInt32());
        Assert.Equal(2, answer.GetProperty("direct").GetInt32());
        Assert.Equal(
            [("lan", "/", 3), ("car", "/", 1), ("lan", "/about", 1), ("main", "/", 1)],
            Pages(answer));
        Assert.Equal([("search.example", 3), ("news.example", 1)], Counted(answer, "referrers", "host"));
        Assert.Equal([("US", 3), ("unknown", 2), ("CA", 1)], Counted(answer, "countries", "country"));
        Assert.Equal(
            [("desktop", 2), ("mobile", 2), ("other", 1), ("tablet", 1)],
            Counted(answer, "devices", "deviceClass"));
    }

    [DbFact]
    public async Task A_site_filter_leaves_out_the_other_sites_in_every_part()
    {
        var session = await SignedIn();
        var at = Utc(2057, 6, 10);
        await Seed(
            View(Site.Lan, "/", at, "search.example", "US", "desktop"),
            View(Site.Lan, "/about", at.AddMinutes(1), null, null, "mobile"),
            View(Site.Car, "/", at.AddMinutes(2), "other.example", "CA", "tablet"),
            View(Site.Main, "/", at.AddMinutes(3), null, "US", "other"));

        var answer = await ReadVisits(session, "2057-06-10", "2057-06-10", "lan");

        Assert.Equal(2, answer.GetProperty("total").GetInt32());
        Assert.Equal(1, answer.GetProperty("direct").GetInt32());
        Assert.Equal([("lan", "/", 1), ("lan", "/about", 1)], Pages(answer));
        Assert.Equal([("search.example", 1)], Counted(answer, "referrers", "host"));
        Assert.Equal([("US", 1), ("unknown", 1)], Counted(answer, "countries", "country"));
        Assert.Equal([("desktop", 1), ("mobile", 1)], Counted(answer, "devices", "deviceClass"));
        Assert.Equal(2, answer.GetProperty("days")[0].GetProperty("views").GetInt32());
    }

    [DbFact]
    public async Task The_pages_and_the_referrers_are_cut_at_twenty_with_ties_broken_by_name()
    {
        var session = await SignedIn();
        var at = Utc(2058, 3, 3);
        var views = new List<PageView>();
        for (var i = 1; i <= 25; i++)
        {
            views.Add(View(Site.Main, $"/p{i:00}", at.AddSeconds(i), $"h{i:00}.example"));
        }

        views.AddRange(Enumerable.Range(0, 5).Select(i => View(Site.Main, "/zzz", at.AddMinutes(i + 1), "zzz.example")));
        await Seed(views);

        var answer = await ReadVisits(session, "2058-03-03", "2058-03-03");

        var pages = Pages(answer);
        Assert.Equal(20, pages.Length);
        Assert.Equal(("main", "/zzz", 5), pages[0]);
        Assert.Equal(Enumerable.Range(1, 19).Select(i => $"/p{i:00}"), pages.Skip(1).Select(p => p.Path));
        var referrers = Counted(answer, "referrers", "host");
        Assert.Equal(20, referrers.Length);
        Assert.Equal(("zzz.example", 5), referrers[0]);
        Assert.Equal(Enumerable.Range(1, 19).Select(i => $"h{i:00}.example"), referrers.Skip(1).Select(r => r.Name));

        // The total counts every view, not only the ones shown.
        Assert.Equal(30, answer.GetProperty("total").GetInt32());
    }

    [DbFact]
    public async Task The_total_and_each_breakdown_add_up_to_the_same_number()
    {
        var session = await SignedIn();
        var views = Enumerable.Range(0, 40)
            .Select(i => View(
                (Site)(i % 4),
                $"/x{i % 7}",
                Utc(2059, 9, 1 + (i % 3), 10, i),
                i % 5 == 0 ? null : $"r{i % 3}.example",
                i % 4 == 0 ? null : "US",
                new[] { "desktop", "mobile", "tablet", "other" }[i % 4]))
            .ToList();
        await Seed(views);

        var answer = await ReadVisits(session, "2059-09-01", "2059-09-03");

        var total = answer.GetProperty("total").GetInt32();
        Assert.Equal(40, total);
        Assert.Equal(total, answer.GetProperty("days").EnumerateArray().Sum(d => d.GetProperty("views").GetInt32()));
        Assert.Equal(total, Counted(answer, "countries", "country").Sum(c => c.Views));
        Assert.Equal(total, Counted(answer, "devices", "deviceClass").Sum(c => c.Views));
        Assert.Equal(total, answer.GetProperty("direct").GetInt32() + Counted(answer, "referrers", "host").Sum(r => r.Views));
    }

    // ---- the errors ----

    private async Task<(long Id, string Mark)> SeedBrowser(
        string mark,
        DateTimeOffset lastSeen,
        string? message = null,
        string type = "TypeError",
        Site? site = Site.Lan,
        int count = 1,
        string stack = "TypeError: x\n    at f (https://example.test/a.js:1:1)",
        string? userAgent = "Mozilla/5.0 test")
    {
        await using var core = database.Core();
        var row = new ClientError
        {
            Source = ErrorSource.Browser,
            Site = site,
            Fingerprint = Guid.NewGuid().ToString("N"),
            Type = type,
            Message = message ?? $"{mark} browser",
            Stack = stack,
            UserAgent = userAgent,
            Count = count,
            FirstSeen = lastSeen.AddHours(-2),
            LastSeen = lastSeen,
            Url = $"/page/{mark}",
        };
        core.ClientErrors.Add(row);
        await core.SaveChangesAsync();
        return (row.Id, mark);
    }

    private async Task<long> SeedApi(
        string mark,
        DateTimeOffset lastSeen,
        string? message = null,
        string type = "InvalidOperationException",
        Site? site = null,
        int count = 1,
        string stack = "   at A.B() in /src/A.cs:line 3")
    {
        await using var core = database.Core();
        var row = new ServerError
        {
            Source = ErrorSource.Api,
            Site = site,
            Fingerprint = Guid.NewGuid().ToString("N"),
            Type = type,
            Message = message ?? $"{mark} api",
            Stack = stack,
            UserAgent = null,
            Count = count,
            FirstSeen = lastSeen.AddHours(-1),
            LastSeen = lastSeen,
            Path = $"/api/{mark}",
        };
        core.ServerErrors.Add(row);
        await core.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<JsonElement> ReadErrors(AdminSession session, string query)
    {
        using var response = await session.Get(Errors + query);
        return await Ok(response);
    }

    private static string[] Messages(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("message").GetString()!)];

    [DbFact]
    public async Task Both_tables_are_merged_newest_first_with_the_fields_of_an_item()
    {
        var session = await SignedIn();
        var mark = Mark();
        var t = Utc(2050, 6, 1);
        var (browserNew, _) = await SeedBrowser(mark, t.AddMinutes(3), count: 7, site: Site.Car);
        var apiNew = await SeedApi(mark, t.AddMinutes(2), count: 3);
        await SeedBrowser(mark, t.AddMinutes(1), message: $"{mark} browser old");
        await SeedApi(mark, t, message: $"{mark} api old");

        var page = await ReadErrors(session, $"?q={mark}");

        Assert.Equal(
            [$"{mark} browser", $"{mark} api", $"{mark} browser old", $"{mark} api old"],
            Messages(page));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);

        var first = page.GetProperty("items")[0];
        Assert.Equal("Browser", first.GetProperty("source").GetString());
        Assert.Equal(browserNew, first.GetProperty("id").GetInt64());
        Assert.Equal("car", first.GetProperty("site").GetString());
        Assert.Equal("TypeError", first.GetProperty("type").GetString());
        Assert.Equal(7, first.GetProperty("count").GetInt32());
        Assert.Equal(t.AddMinutes(3).AddHours(-2), first.GetProperty("firstSeen").GetDateTimeOffset());
        Assert.Equal(t.AddMinutes(3), first.GetProperty("lastSeen").GetDateTimeOffset());
        Assert.Equal($"/page/{mark}", first.GetProperty("pathOrUrl").GetString());

        var second = page.GetProperty("items")[1];
        Assert.Equal("Api", second.GetProperty("source").GetString());
        Assert.Equal(apiNew, second.GetProperty("id").GetInt64());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("site").ValueKind);
        Assert.Equal($"/api/{mark}", second.GetProperty("pathOrUrl").GetString());
    }

    [DbFact]
    public async Task The_source_and_the_site_filters_narrow_the_list()
    {
        var session = await SignedIn();
        var mark = Mark();
        var t = Utc(2050, 6, 2);
        await SeedBrowser(mark, t.AddMinutes(1), message: $"{mark} lan browser", site: Site.Lan);
        await SeedBrowser(mark, t.AddMinutes(2), message: $"{mark} dev browser", site: Site.Dev);
        await SeedApi(mark, t.AddMinutes(3), message: $"{mark} api none", site: null);
        await SeedApi(mark, t.AddMinutes(4), message: $"{mark} api lan", site: Site.Lan);

        Assert.Equal([$"{mark} api lan", $"{mark} api none"], Messages(await ReadErrors(session, $"?q={mark}&source=Api")));
        Assert.Equal([$"{mark} dev browser", $"{mark} lan browser"], Messages(await ReadErrors(session, $"?q={mark}&source=Browser")));
        Assert.Equal([$"{mark} api lan", $"{mark} lan browser"], Messages(await ReadErrors(session, $"?q={mark}&site=lan")));
        Assert.Equal([$"{mark} lan browser"], Messages(await ReadErrors(session, $"?q={mark}&site=lan&source=Browser")));
    }

    [DbFact]
    public async Task The_search_reads_the_message_and_the_type_as_text_not_as_a_pattern()
    {
        var session = await SignedIn();
        var mark = Mark();
        var t = Utc(2050, 6, 3);
        await SeedBrowser(mark, t.AddMinutes(1), message: $"{mark} 50%_off\\");
        await SeedBrowser(mark, t.AddMinutes(2), message: $"{mark} 50xxoff");
        await SeedApi(mark, t.AddMinutes(3), message: "plain", type: $"{mark}.WeirdException");

        Assert.Equal([$"{mark} 50%_off\\"], Messages(await ReadErrors(session, $"?q={Uri.EscapeDataString($"{mark} 50%_off\\")}")));
        Assert.Equal(["plain"], Messages(await ReadErrors(session, $"?q={mark.ToUpperInvariant()}.weird")));
        Assert.Empty((await ReadErrors(session, $"?q={Uri.EscapeDataString($"{mark}%")}")).GetProperty("items").EnumerateArray());
    }

    [DbFact]
    public async Task A_list_message_is_cut_at_200_and_the_detail_has_all_of_it()
    {
        var session = await SignedIn();
        var mark = Mark();
        var message = mark + new string('x', 400);
        var (id, _) = await SeedBrowser(mark, Utc(2050, 6, 4), message: message);

        var page = await ReadErrors(session, $"?q={mark}");
        using var detail = await session.Get($"{Errors}/browser/{id}");
        var full = await Ok(detail);

        Assert.Equal(message[..200], Messages(page).Single());
        Assert.Equal(message, full.GetProperty("message").GetString());
    }

    [DbFact]
    public async Task A_message_with_html_in_it_comes_back_as_the_text_it_is()
    {
        var session = await SignedIn();
        var mark = Mark();
        var message = $"{mark} <img src=x onerror=alert(1)> & \"quoted\"";
        await SeedBrowser(mark, Utc(2050, 6, 5), message: message);

        using var response = await session.Get($"{Errors}?q={Uri.EscapeDataString(mark)}");
        var page = await Ok(response);

        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(message, Messages(page).Single());
    }

    [DbFact]
    public async Task Pages_follow_the_cursor_across_both_tables_with_equal_last_seen_and_miss_and_repeat_nothing()
    {
        var session = await SignedIn();
        var mark = Mark();
        var tie = Utc(2050, 7, 1);
        var expected = new List<string>();

        // Three rows of each table with one last seen, a newer one before them and an older one after.
        await SeedBrowser(mark, tie.AddMinutes(5), message: $"{mark} newest");
        expected.Add($"{mark} newest");
        var apiIds = new List<long>();
        var browserIds = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            apiIds.Add(await SeedApi(mark, tie, message: $"{mark} api {i}"));
            browserIds.Add((await SeedBrowser(mark, tie, message: $"{mark} browser {i}")).Id);
        }

        await SeedApi(mark, tie.AddMinutes(-5), message: $"{mark} oldest");

        // Last seen, newest first; then the source (Api before Browser); then the id, high to low.
        expected.AddRange(apiIds.Zip(Enumerable.Range(0, 3)).OrderByDescending(p => p.First).Select(p => $"{mark} api {p.Second}"));
        expected.AddRange(browserIds.Zip(Enumerable.Range(0, 3)).OrderByDescending(p => p.First).Select(p => $"{mark} browser {p.Second}"));
        expected.Add($"{mark} oldest");

        var seen = new List<string>();
        string? before = null;
        var pages = 0;
        do
        {
            var query = $"?q={mark}&limit=2" + (before is null ? "" : $"&before={before}");
            var page = await ReadErrors(session, query);
            seen.AddRange(Messages(page));
            before = page.GetProperty("next").GetString();
            pages++;
            Assert.True(pages <= 10, "the cursor does not end");
        }
        while (before is not null);

        Assert.Equal(expected, seen);
        Assert.Equal(4, pages);
    }

    [DbFact]
    public async Task The_last_page_has_no_next_and_a_full_page_that_ends_the_list_has_none_either()
    {
        var session = await SignedIn();
        var mark = Mark();
        await SeedApi(mark, Utc(2050, 8, 1), message: $"{mark} a");
        await SeedBrowser(mark, Utc(2050, 8, 2), message: $"{mark} b");

        var exact = await ReadErrors(session, $"?q={mark}&limit=2");
        var more = await ReadErrors(session, $"?q={mark}&limit=1");

        Assert.Equal(2, exact.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, exact.GetProperty("next").ValueKind);
        Assert.Equal(1, more.GetProperty("items").GetArrayLength());
        Assert.NotEqual(JsonValueKind.Null, more.GetProperty("next").ValueKind);
    }

    [DbTheory]
    [InlineData("?source=Edge", "source")]
    [InlineData("?source=api", "source")]
    [InlineData("?site=admin", "site")]
    [InlineData("?site=Lan", "site")]
    [InlineData("?limit=0", "limit")]
    [InlineData("?limit=101", "limit")]
    [InlineData("?limit=ten", "limit")]
    [InlineData("?before=not-a-cursor", "before")]
    [InlineData("?q=a%0Ab", "q")]
    [InlineData("?source=Edge&limit=0&before=x", "source", "limit", "before")]
    public async Task A_bad_errors_query_is_a_400_keyed_by_the_parameter(string query, params string[] keys)
    {
        var session = await SignedIn();

        using var response = await session.Get(Errors + query);

        Assert.Equal(keys.Order(StringComparer.Ordinal), (await ErrorKeys(response)).Order(StringComparer.Ordinal));
    }

    [DbFact]
    public async Task The_detail_has_the_whole_record_of_either_source()
    {
        var session = await SignedIn();
        var mark = Mark();
        var t = Utc(2050, 9, 1);
        var (browserId, _) = await SeedBrowser(mark, t, count: 4, stack: "TypeError: x\n    at f (a.js:1:1)", userAgent: "Agent/1");
        var apiId = await SeedApi(mark, t, count: 2, stack: "   at A.B()\n   at C.D()");

        using var browser = await session.Get($"{Errors}/browser/{browserId}");
        using var api = await session.Get($"{Errors}/api/{apiId}");
        var b = await Ok(browser);
        var a = await Ok(api);

        Assert.Equal("Browser", b.GetProperty("source").GetString());
        Assert.Equal(browserId, b.GetProperty("id").GetInt64());
        Assert.Equal("lan", b.GetProperty("site").GetString());
        Assert.Equal("TypeError: x\n    at f (a.js:1:1)", b.GetProperty("stack").GetString());
        Assert.Equal("Agent/1", b.GetProperty("userAgent").GetString());
        Assert.Equal(4, b.GetProperty("count").GetInt32());
        Assert.Equal(t, b.GetProperty("lastSeen").GetDateTimeOffset());
        Assert.Equal(t.AddHours(-2), b.GetProperty("firstSeen").GetDateTimeOffset());
        Assert.Equal($"/page/{mark}", b.GetProperty("pathOrUrl").GetString());

        Assert.Equal("Api", a.GetProperty("source").GetString());
        Assert.Equal(apiId, a.GetProperty("id").GetInt64());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("site").ValueKind);
        Assert.Equal("   at A.B()\n   at C.D()", a.GetProperty("stack").GetString());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("userAgent").ValueKind);
        Assert.Equal($"/api/{mark}", a.GetProperty("pathOrUrl").GetString());
    }

    [DbTheory]
    [InlineData("API", "1")]
    [InlineData("Browser", "1")]
    [InlineData("edge", "1")]
    [InlineData("server", "1")]
    [InlineData("api", "0")]
    [InlineData("api", "-1")]
    [InlineData("api", "abc")]
    [InlineData("api", "1e3")]
    [InlineData("api", "+5")]
    [InlineData("api", "07")]
    [InlineData("api", "99999999999999999999")]
    [InlineData("browser", "9223372036854775807")]
    public async Task A_source_that_is_not_exactly_api_or_browser_or_an_id_that_is_not_a_positive_integer_is_a_404(string source, string id)
    {
        var session = await SignedIn();

        using var response = await session.Get($"{Errors}/{source}/{id}");

        await FormsHost.AssertProblem(response, HttpStatusCode.NotFound);
    }
}
