using System.Net;
using System.Text.Json.Nodes;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Api.Telemetry;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Tests.Telemetry;

public class BeaconEndpointTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";
    private const string Phone = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1";

    // The limit of the host's error write in these tests, which are meant to finish it. The production limit (2 s) is
    // pinned on its own, below: a busy machine (a cold data model, a first connection, a slow disk) must not turn a
    // slow first write into a missing row (issues #65, #132 and #135), so a miss here is a real failure.
    private static readonly TimeSpan LongLimit = TimeSpan.FromSeconds(60);

    private readonly FormsHost host = new(
        database,
        services =>
        {
            // The writer's own loop never races a test: a test flushes by hand.
            services.Configure<TelemetryOptions>(options => options.FlushInterval = TimeSpan.FromHours(1));
            UseLongLimit(services);
        });

    // Removes the registration of the beacon's write limit and adds one with LongLimit.
    private static void UseLongLimit(IServiceCollection services)
    {
        services.RemoveAll<ClientErrorWriteLimit>();
        services.AddSingleton(new ClientErrorWriteLimit { Value = LongLimit });
    }

    public void Dispose() => host.Dispose();

    // A path no other test uses, so tests that share the database never see each other's rows.
    private static string NewPath() => $"/t-{Guid.NewGuid():N}";

    private static JsonObject View(string path, string? referrer = null)
    {
        var view = new JsonObject { ["type"] = "view", ["path"] = path };
        if (referrer is not null)
        {
            view["referrer"] = referrer;
        }

        return view;
    }

    private static JsonObject Vital(string path, string metric, JsonNode? value) =>
        new() { ["type"] = "vital", ["path"] = path, ["metric"] = metric, ["value"] = value };

    private static JsonObject Failure(string path, string name = "TypeError", string message = "boom", string? stack = null)
    {
        var error = new JsonObject { ["type"] = "error", ["path"] = path, ["name"] = name, ["message"] = message };
        if (stack is not null)
        {
            error["stack"] = stack;
        }

        return error;
    }

    private static JsonObject Batch(params JsonNode[] events) => new() { ["events"] = new JsonArray(events) };

    private async Task<HttpResponseMessage> SendAsync(
        string site,
        JsonNode body,
        string? userAgent = Chrome,
        string? client = null,
        string contentType = "application/json",
        Action<HttpRequestMessage>? configure = null)
    {
        var response = await host.PostText($"/api/{site}/beacon", body.ToJsonString(), client, userAgent, contentType, configure);
        AssertNoCookie(response);
        return response;
    }

    // Whatever the answer, a beacon never sets a cookie.
    private static void AssertNoCookie(HttpResponseMessage response)
    {
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.False(response.Content.Headers.Contains("Set-Cookie"));
    }

    private Task FlushAsync() => host.Services.GetRequiredService<TelemetryWriter>().FlushAsync();

    private async Task<List<PageView>> ViewsAsync(string path)
    {
        await using var db = database.Core();
        return await db.PageViews.AsNoTracking().Where(v => v.Path == path).ToListAsync();
    }

    private async Task<List<WebVital>> VitalsAsync(string path)
    {
        await using var db = database.Core();
        return await db.WebVitals.AsNoTracking().Where(v => v.Path == path).ToListAsync();
    }

    private async Task<List<ClientError>> ErrorsAsync(string url)
    {
        await using var db = database.Core();
        return await db.ClientErrors.AsNoTracking().Where(e => e.Url == url).ToListAsync();
    }

    [DbFact]
    public async Task A_view_is_204_with_no_body_and_is_stored_without_an_ip_or_a_raw_user_agent()
    {
        var path = NewPath();

        using var response = await SendAsync("lan", Batch(View(path, "https://www.google.com/search?q=secret")), Phone, FormsHost.NewClient());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        await FlushAsync();
        var row = Assert.Single(await ViewsAsync(path));
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal("www.google.com", row.ReferrerHost);
        Assert.Equal("mobile", row.DeviceClass);
        Assert.Null(row.Country);
        Assert.Equal(host.Time.GetUtcNow(), row.At);
    }

    [DbTheory]
    [InlineData("main")]
    [InlineData("lan")]
    [InlineData("car")]
    [InlineData("dev")]
    public async Task Every_public_site_takes_a_beacon_and_stores_it_under_its_own_key(string site)
    {
        var path = NewPath();

        using var response = await SendAsync(site, Batch(View(path)));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        Assert.Equal(PublicSitesParse(site), Assert.Single(await ViewsAsync(path)).Site);
    }

    private static Site PublicSitesParse(string site) => PublicSites.TryParse(site, out var parsed) ? parsed : throw new ArgumentException(site);

    [DbTheory]
    [InlineData("Lan")]
    [InlineData("LAN")]
    [InlineData("admin")]
    [InlineData("x")]
    [InlineData("lan%20")]
    [InlineData("main2")]
    public async Task Any_other_site_is_a_404_and_writes_nothing(string site)
    {
        var path = NewPath();

        using var response = await SendAsync(site, Batch(View(path)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await FlushAsync();
        Assert.Empty(await ViewsAsync(path));
    }

    [DbFact]
    public async Task The_country_is_the_edges_and_the_clients_own_header_without_the_key_is_ignored()
    {
        var withKey = NewPath();
        var withoutKey = NewPath();

        using (await SendAsync("lan", Batch(View(withKey)), configure: request => request.Headers.TryAddWithoutValidation("X-Client-Country", "CA")))
        {
        }

        // No X-Edge-Key: the request is a stranger's, and its country header means nothing.
        var stranger = new HttpRequestMessage(HttpMethod.Post, "/api/lan/beacon")
        {
            Content = new StringContent(Batch(View(withoutKey)).ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        stranger.Headers.TryAddWithoutValidation("X-Client-Country", "FR");
        using (var response = await host.Client.SendAsync(stranger))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            AssertNoCookie(response);
        }

        await FlushAsync();
        Assert.Equal("CA", Assert.Single(await ViewsAsync(withKey)).Country);
        Assert.Null(Assert.Single(await ViewsAsync(withoutKey)).Country);
    }

    [DbTheory]
    [InlineData("https://lan.actionjacksoninstalls.com/about", null)]
    [InlineData("http://lan.localhost:8080/", null)]
    [InlineData("https://car.actionjacksoninstalls.com/", "car.actionjacksoninstalls.com")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("not a url", null)]
    [InlineData("https://Example.COM/a?b=c#d", "example.com")]
    public async Task A_referrer_keeps_only_its_host_and_never_the_sites_own(string referrer, string? expected)
    {
        var path = NewPath();

        using var response = await SendAsync("lan", Batch(View(path, referrer)));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        Assert.Equal(expected, Assert.Single(await ViewsAsync(path)).ReferrerHost);
    }

    [DbTheory]
    [InlineData(null, "other")]
    [InlineData(Chrome, "desktop")]
    [InlineData(Phone, "mobile")]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148", "tablet")]
    public async Task The_device_class_comes_from_the_user_agent(string? userAgent, string expected)
    {
        var path = NewPath();

        using var response = await SendAsync("lan", Batch(View(path)), userAgent);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        Assert.Equal(expected, Assert.Single(await ViewsAsync(path)).DeviceClass);
    }

    [DbFact]
    public async Task A_bot_gets_a_204_and_nothing_is_written_for_views_vitals_or_errors()
    {
        var path = NewPath();

        using var response = await SendAsync(
            "lan",
            Batch(View(path), Vital(path, "LCP", 1200), Failure(path)),
            "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        Assert.Empty(await ViewsAsync(path));
        Assert.Empty(await VitalsAsync(path));
        Assert.Empty(await ErrorsAsync(path));
    }

    [DbFact]
    public async Task A_vital_is_stored_rounded_once_to_three_decimals()
    {
        var path = NewPath();

        using var response = await SendAsync("car", Batch(Vital(path, "CLS", 0.12345), Vital(path, "LCP", 1234.5678), Vital(path, "TTFB", 0)));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        var rows = await VitalsAsync(path);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(Site.Car, row.Site));
        Assert.Equal(0.123m, rows.Single(r => r.Metric == "CLS").Value);
        Assert.Equal(1234.568m, rows.Single(r => r.Metric == "LCP").Value);
        Assert.Equal(0m, rows.Single(r => r.Metric == "TTFB").Value);
    }

    [DbFact]
    public async Task A_browser_error_is_one_row_per_fingerprint_with_a_count_and_keeps_a_cut_user_agent()
    {
        var path = NewPath();
        var stack = "TypeError: x\n    at renderCard (https://lan.actionjacksoninstalls.com/main-AAAA.js:10:2)";
        var longAgent = Chrome + new string('x', 700);

        using (await SendAsync("lan", Batch(Failure(path, "TypeError", "bad index 4", stack)), longAgent))
        {
        }

        using (await SendAsync("lan", Batch(Failure(path, "TypeError", "bad index 99", stack.Replace(":10:2", ":77:9", StringComparison.Ordinal))), Chrome))
        {
        }

        // Errors are written at once: no flush is needed.
        var row = Assert.Single(await ErrorsAsync(path));
        Assert.Equal(2, row.Count);
        Assert.Equal(ErrorSource.Browser, row.Source);
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal("TypeError", row.Type);
        Assert.Equal("bad index 99", row.Message);
        Assert.Matches("^[0-9a-f]{64}$", row.Fingerprint);
        Assert.Equal(Chrome, row.UserAgent);
        Assert.Equal(host.Time.GetUtcNow(), row.FirstSeen);
    }

    [DbFact]
    public async Task A_long_browser_user_agent_is_cut_to_512_characters()
    {
        var path = NewPath();

        using var response = await SendAsync("lan", Batch(Failure(path)), Chrome + new string('x', 700));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(512, Assert.Single(await ErrorsAsync(path)).UserAgent!.Length);
    }

    [DbFact]
    public async Task The_same_error_on_another_site_is_another_row()
    {
        var path = NewPath();

        using (await SendAsync("lan", Batch(Failure(path))))
        {
        }

        using (await SendAsync("car", Batch(Failure(path))))
        {
        }

        Assert.Equal(2, (await ErrorsAsync(path)).Count);
    }

    [DbFact]
    public async Task Long_error_text_is_cut_not_refused()
    {
        var path = NewPath();

        using var response = await SendAsync(
            "lan",
            Batch(Failure(path, new string('n', 300), new string('m', 900), new string('s', 9000))));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = Assert.Single(await ErrorsAsync(path));
        Assert.Equal(100, row.Type.Length);
        Assert.Equal(500, row.Message.Length);
        Assert.Equal(4000, row.Stack.Length);
    }

    [DbFact]
    public async Task A_mixed_batch_writes_every_kind()
    {
        var path = NewPath();

        using var response = await SendAsync("dev", Batch(View(path), Vital(path, "INP", 80), Failure(path)));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await FlushAsync();
        Assert.Single(await ViewsAsync(path));
        Assert.Single(await VitalsAsync(path));
        Assert.Single(await ErrorsAsync(path));
    }

    [DbFact]
    public async Task A_bad_event_makes_the_whole_request_a_400_keyed_by_its_path_and_writes_nothing()
    {
        var path = NewPath();

        using var response = await SendAsync("lan", Batch(View(path), View(path), Vital(path, "lcp", 5)));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("events[2].metric", out _));
        await FlushAsync();
        Assert.Empty(await ViewsAsync(path));
    }

    [DbTheory]
    [InlineData("//evil", "events[0].path")]
    [InlineData("/a?b", "events[0].path")]
    [InlineData("/a#b", "events[0].path")]
    [InlineData("a", "events[0].path")]
    public async Task A_bad_path_is_a_400(string path, string key)
    {
        using var response = await SendAsync("lan", Batch(View(path)));

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty(key, out _));
    }

    [DbFact]
    public async Task A_path_of_513_characters_is_a_400_and_512_is_not()
    {
        using (var ok = await SendAsync("lan", Batch(View("/" + new string('a', 511)))))
        {
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        }

        using var response = await SendAsync("lan", Batch(View("/" + new string('a', 512))));
        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task Zero_events_and_twenty_one_events_are_a_400_and_twenty_pass()
    {
        using var none = await SendAsync("lan", Batch());
        var problem = await FormsHost.AssertProblem(none, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("events", out _));

        using var twentyOne = await SendAsync("lan", Batch([.. Enumerable.Range(0, 21).Select(_ => (JsonNode)View("/"))]));
        await FormsHost.AssertProblem(twentyOne, HttpStatusCode.BadRequest);

        using var twenty = await SendAsync("lan", Batch([.. Enumerable.Range(0, 20).Select(_ => (JsonNode)View("/"))]));
        Assert.Equal(HttpStatusCode.NoContent, twenty.StatusCode);
    }

    [DbTheory]
    [InlineData("-1")]
    [InlineData("600001")]
    [InlineData("1e999")]
    [InlineData("\"NaN\"")]
    [InlineData("\"12\"")]
    [InlineData("null")]
    public async Task A_bad_vital_value_is_a_400(string value)
    {
        var body = $$"""{"events":[{"type":"vital","path":"/","metric":"LCP","value":{{value}}}]}""";

        using var response = await host.PostText("/api/lan/beacon", body, userAgent: Chrome);

        AssertNoCookie(response);
        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("events[0].value", out _));
    }

    [DbFact]
    public async Task A_cls_over_100_is_a_400()
    {
        using var response = await SendAsync("lan", Batch(Vital("/", "CLS", 100.5)));

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbTheory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"events\":\"x\"}")]
    [InlineData("{\"events\":[null]}")]
    public async Task A_body_that_is_not_a_beacon_is_a_400(string body)
    {
        using var response = await host.PostText("/api/lan/beacon", body, userAgent: Chrome);

        AssertNoCookie(response);
        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task A_body_of_16_KiB_passes_and_one_byte_more_is_a_413()
    {
        var json = Batch(View("/")).ToJsonString();

        using var exact = await host.PostText("/api/lan/beacon", json + new string(' ', 16 * 1024 - json.Length), userAgent: Chrome);
        using var over = await host.PostText("/api/lan/beacon", json + new string(' ', 16 * 1024 - json.Length + 1), userAgent: Chrome);

        AssertNoCookie(exact);
        AssertNoCookie(over);
        Assert.Equal(HttpStatusCode.NoContent, exact.StatusCode);
        await FormsHost.AssertProblem(over, HttpStatusCode.RequestEntityTooLarge);
    }

    [DbTheory]
    [InlineData("application/json")]
    [InlineData("application/json; charset=utf-8")]
    [InlineData("text/plain")]
    [InlineData("text/plain;charset=UTF-8")]
    [InlineData("TEXT/PLAIN")]
    public async Task Json_and_plain_text_are_accepted(string contentType)
    {
        // navigator.sendBeacon with a string sends text/plain.
        using var response = await SendAsync("lan", Batch(View("/")), contentType: contentType);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [DbTheory]
    [InlineData("text/html")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("application/xml")]
    [InlineData("multipart/form-data; boundary=x")]
    public async Task Any_other_content_type_is_a_415(string contentType)
    {
        using var response = await SendAsync("lan", Batch(View("/")), contentType: contentType);

        await FormsHost.AssertProblem(response, HttpStatusCode.UnsupportedMediaType);
    }

    [DbFact]
    public async Task The_61st_request_from_one_client_in_a_minute_is_a_429_with_no_cookie()
    {
        var client = FormsHost.NewClient();
        for (var i = 0; i < 60; i++)
        {
            using var ok = await SendAsync("lan", Batch(View("/")), client: client);
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        }

        using var refused = await SendAsync("lan", Batch(View("/")), client: client);

        await FormsHost.AssertProblem(refused, (HttpStatusCode)429);
        Assert.True(refused.Headers.Contains("Retry-After"));

        // Another client has its own bucket.
        using var other = await SendAsync("lan", Batch(View("/")));
        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
    }

    [DbFact]
    public void The_production_write_limit_of_browser_errors_is_2_seconds()
    {
        // A host as production builds it: no test registration. What this pins: the limit is the server error
        // recorder's 2 seconds.
        using var production = new FormsHost(database);

        var limit = production.Services.GetRequiredService<ClientErrorWriteLimit>();

        Assert.Equal(TimeSpan.FromSeconds(2), ServerErrorRecorder.RecordTimeout);
        Assert.Equal(ServerErrorRecorder.RecordTimeout, limit.Value);
    }

    [DbFact]
    public async Task A_get_is_a_405_and_sets_no_cookie()
    {
        using var response = await host.Get("/api/lan/beacon");

        AssertNoCookie(response);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [DbFact]
    public async Task A_full_queue_drops_rows_and_never_fails_the_request()
    {
        using var small = new FormsHost(
            database,
            services => services.Configure<TelemetryOptions>(options =>
            {
                options.ChannelCapacity = 2;
                options.FlushInterval = TimeSpan.FromHours(1);
            }));
        var path = NewPath();

        using var response = await small.PostText(
            "/api/lan/beacon",
            Batch(View(path), View(path), View(path), View(path), View(path)).ToJsonString(),
            userAgent: Chrome);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var queue = small.Services.GetRequiredService<TelemetryQueue>();
        Assert.Equal(3, queue.Dropped);
        await small.Services.GetRequiredService<TelemetryWriter>().FlushAsync();
        Assert.Equal(2, (await ViewsAsync(path)).Count);
    }

    [DbFact]
    public async Task A_database_without_the_tables_never_fails_the_beacon()
    {
        // The migration never ran here, so every write fails.
        var empty = new EmptyTestDatabase();
        await empty.InitializeAsync();
        try
        {
            using var broken = new FormsHost(
                empty,
                services => services.Configure<TelemetryOptions>(options => options.FlushInterval = TimeSpan.FromHours(1)));

            using var response = await broken.PostText(
                "/api/lan/beacon",
                Batch(View("/"), Failure("/")).ToJsonString(),
                userAgent: Chrome);

            // The error is written at once into a database with no tables: logged, not raised.
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            await broken.Services.GetRequiredService<TelemetryWriter>().FlushAsync();
            Assert.Contains(broken.Logs.Lines, line => line.Message.StartsWith("Could not record 1 browser errors", StringComparison.Ordinal));
            Assert.Contains(broken.Logs.Lines, line => line.Message.StartsWith("Could not write 1 telemetry rows", StringComparison.Ordinal));
        }
        finally
        {
            await empty.DisposeAsync();
        }
    }

    [DbFact]
    public async Task The_answer_to_a_valid_beacon_has_only_the_headers_of_a_204()
    {
        using var response = await SendAsync("lan", Batch(View("/")));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Null(response.Content.Headers.ContentType);
    }
}
