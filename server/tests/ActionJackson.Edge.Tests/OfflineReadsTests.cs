using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Edge.Offline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Yarp.ReverseProxy.Forwarder;

namespace ActionJackson.Edge.Tests;

public class OfflineReadsTests
{
    private const string Lan = "lan.actionjacksoninstalls.com";
    private const string Car = "car.actionjacksoninstalls.com";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // An edge that has the sample snapshot, a clock an hour after it was made, and an API the breaker says is down.
    private sealed class Rig : IAsyncDisposable
    {
        public required EdgeHost Host { get; init; }

        public required Snaps.Backend Api { get; init; }

        public required FakeTimeProvider Time { get; init; }

        public EdgeSnapshot Snapshot { get; init; } = Snaps.Sample();

        public static async Task<Rig> StartAsync(
            EdgeSnapshot? snapshot = null,
            bool down = true,
            bool fetch = true,
            IDictionary<string, string?>? settings = null)
        {
            snapshot ??= Snaps.Sample();
            var time = new FakeTimeProvider(Snaps.AsOf.AddHours(1));
            var api = await Snaps.Backend.StartAsync(snapshot);
            var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan", "car"), api.Url, settings, time);
            if (fetch)
            {
                await host.Refresher.RefreshAsync(CancellationToken.None);
            }

            if (down)
            {
                host.Health.MarkDown();
            }

            return new Rig { Host = host, Api = api, Time = time, Snapshot = snapshot };
        }

        public Task<HttpResponseMessage> GetAsync(string path, string host = Lan, string? remote = null, int? port = null) =>
            Host.Client.SendAsync(Host.Request(HttpMethod.Get, path, host, remote, port));

        public Task<HttpResponseMessage> PostAsync(string path, string body, string host = Lan, string? remote = null, int? port = null, string type = "application/json")
        {
            var request = Host.Request(HttpMethod.Post, path, host, remote, port);
            request.Content = new StringContent(body, Encoding.UTF8, type);
            return Host.Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Api.DisposeAsync();
        }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Web);

    private const string LanQuery = "/api/lan/availability?from=2026-11-24&to=2026-11-26&kind=survey";

    // What the API answers for the same query and data, by Core's own code.
    private static string ExpectedAvailability(EdgeSnapshot snapshot, Site site, DateTimeOffset now, string query)
    {
        var options = SiteOptions.BookingFor(site);
        var parsed = Availability.Parse(
            name => System.Web.HttpUtility.ParseQueryString(query).GetValues(name) ?? [],
            BusinessTime.LocalDate(now),
            options);
        var data = site == Site.Lan ? snapshot.Lan : snapshot.Car;
        return Serialize(Availability.Answer(data.ToBookingRules(now, options.Limits.DaysAhead), parsed.Query!));
    }

    [Fact]
    public async Task While_the_breaker_is_down_availability_is_answered_from_the_snapshot_with_the_age_of_its_data()
    {
        await using var rig = await Rig.StartAsync();

        using var response = await rig.GetAsync(LanQuery);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2026-11-23T18:00:00.0000000Z", Assert.Single(response.Headers.GetValues("X-Data-As-Of")));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ExpectedAvailability(rig.Snapshot, Site.Lan, rig.Time.GetUtcNow(), "from=2026-11-24&to=2026-11-26&kind=survey"), await response.Content.ReadAsStringAsync());
        Assert.Empty(rig.Api.Forwarded);
    }

    [Fact]
    public async Task The_car_availability_is_answered_from_the_car_part_of_the_snapshot()
    {
        var booked = new BookedSlot(
            BusinessTime.ToInstant(new DateOnly(2026, 11, 24), new TimeOnly(9, 0)),
            BusinessTime.ToInstant(new DateOnly(2026, 11, 24), new TimeOnly(10, 0)),
            BookingKinds.CarConsult);
        var snapshot = Snaps.Sample() with { Car = Snaps.Sample().Car with { Booked = [booked] } };
        await using var rig = await Rig.StartAsync(snapshot);

        using var response = await rig.GetAsync("/api/car/availability?from=2026-11-24&to=2026-11-24&kind=car-consult", Car);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(ExpectedAvailability(snapshot, Site.Car, rig.Time.GetUtcNow(), "from=2026-11-24&to=2026-11-24&kind=car-consult"), body);
        Assert.DoesNotContain("\"09:00\"", body);
        Assert.Contains("\"10:00\"", body);
    }

    [Fact]
    public async Task The_lan_price_list_is_the_api_answer_for_the_snapshots_price_book()
    {
        await using var rig = await Rig.StartAsync();

        using var response = await rig.GetAsync("/api/lan/quotes/pricing");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            Serialize(PricingResponse.From(rig.Snapshot.Lan.ToPriceBook(), SiteOptions.For(Site.Lan))),
            await response.Content.ReadAsStringAsync());
        Assert.NotNull(response.Headers.GetValues("X-Data-As-Of"));
    }

    [Fact]
    public async Task The_lan_calculate_is_priced_by_the_calculator_from_the_snapshots_prices_and_the_body_that_was_sent()
    {
        await using var rig = await Rig.StartAsync();
        const string Body = "{\"runs\":{\"cat6\":2}}";
        var input = JsonSerializer.Deserialize<CalculateInput>(Body, Web)!;

        using var response = await rig.PostAsync("/api/lan/quotes/calculate", Body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = PublicCalculations.Lan(input, SiteOptions.For(Site.Lan), rig.Snapshot.Lan.ToPriceBook());
        Assert.Equal(Serialize(expected.Answer), await response.Content.ReadAsStringAsync());
        Assert.Equal(200m, expected.Answer!.Subtotal);
    }

    [Fact]
    public async Task The_car_calculate_prices_a_listed_vehicle_that_we_supply_and_makes_any_other_a_request()
    {
        await using var rig = await Rig.StartAsync();

        using var priced = await rig.PostAsync(
            "/api/car/quotes/calculate",
            "{\"vehicle\":{\"year\":2020,\"make\":\"Honda\",\"model\":\"Civic\"},\"services\":[\"car-audio\"],\"equipment\":\"we-supply\"}",
            Car);
        using var request = await rig.PostAsync(
            "/api/car/quotes/calculate",
            "{\"vehicle\":{\"year\":2020,\"make\":\"Honda\",\"model\":\"Civic\"},\"services\":[\"car-audio\"],\"equipment\":\"not-sure\"}",
            Car);

        var pricedJson = await priced.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True(pricedJson!["priced"]!.GetValue<bool>());
        Assert.Equal(2.5m * 62.5m + 199.99m, pricedJson["total"]!.GetValue<decimal>());
        var requestJson = await request.Content.ReadFromJsonAsync<JsonObject>();
        Assert.False(requestJson!["priced"]!.GetValue<bool>());
        Assert.Null(requestJson["total"]);
        Assert.Null(requestJson["subtotal"]);
        Assert.Empty(requestJson["lines"]!.AsArray());
    }

    [Fact]
    public async Task The_clock_is_the_edges_not_the_snapshots_so_days_past_the_window_at_export_are_answered_by_their_rules()
    {
        // A blackout date and a held time three months and a few days after the snapshot was made, which the 90-day window of that moment
        // did not reach. The edge's clock is 20 days on, so the window reaches them now.
        var blackout = new DateOnly(2027, 2, 25);
        var heldDay = new DateOnly(2027, 2, 26);
        var held = new BookedSlot(
            BusinessTime.ToInstant(heldDay, new TimeOnly(9, 0)),
            BusinessTime.ToInstant(heldDay, new TimeOnly(11, 0)),
            BookingKinds.Survey);
        var snapshot = Snaps.Sample(lanBlackouts: [blackout], lanBooked: [held]);
        await using var rig = await Rig.StartAsync(snapshot, settings: new Dictionary<string, string?> { ["Edge:SnapshotMaxAge"] = "30.00:00:00" });
        rig.Time.SetUtcNow(Snaps.AsOf.AddDays(20));

        using var response = await rig.GetAsync("/api/lan/availability?from=2027-02-25&to=2027-02-27&kind=survey");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var days = (await response.Content.ReadFromJsonAsync<JsonObject>())!["days"]!.AsArray();
        Assert.Empty(days[0]!["starts"]!.AsArray());
        var heldStarts = days[1]!["starts"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        Assert.DoesNotContain("09:00", heldStarts);
        Assert.DoesNotContain("10:00", heldStarts);
        Assert.DoesNotContain("08:00", heldStarts);
        Assert.Contains("11:00", heldStarts);
        Assert.NotEmpty(days[2]!["starts"]!.AsArray());
        Assert.Equal(
            ExpectedAvailability(snapshot, Site.Lan, rig.Time.GetUtcNow(), "from=2027-02-25&to=2027-02-27&kind=survey"),
            await ReadAgainAsync(rig, "/api/lan/availability?from=2027-02-25&to=2027-02-27&kind=survey"));
    }

    private static async Task<string> ReadAgainAsync(Rig rig, string path)
    {
        using var again = await rig.GetAsync(path, remote: "203.0.113.77");
        return await again.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Starts_of_today_that_have_passed_by_the_edges_clock_are_not_offered()
    {
        await using var rig = await Rig.StartAsync();
        // 15:30 Chicago on the day of the snapshot (21:30 UTC).
        rig.Time.SetUtcNow(new DateTimeOffset(2026, 11, 23, 21, 30, 0, TimeSpan.Zero));

        using var response = await rig.GetAsync("/api/lan/availability?from=2026-11-23&to=2026-11-23&kind=survey");

        var starts = (await response.Content.ReadFromJsonAsync<JsonObject>())!["days"]![0]!["starts"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        Assert.DoesNotContain("08:00", starts);
        Assert.DoesNotContain("15:00", starts);
        Assert.Equal(
            ExpectedAvailability(rig.Snapshot, Site.Lan, rig.Time.GetUtcNow(), "from=2026-11-23&to=2026-11-23&kind=survey"),
            await ReadAgainAsync(rig, "/api/lan/availability?from=2026-11-23&to=2026-11-23&kind=survey"));
    }

    [Fact]
    public async Task Another_request_under_api_is_still_the_503_while_the_breaker_is_down()
    {
        await using var rig = await Rig.StartAsync();
        await rig.Api.DisposeAsync();
        var host = rig.Host;

        using var post = await host.Client.SendAsync(Post(host, "/api/lan/consultations"));
        using var get = await host.GetAsync("/api/lan/quotes", Lan);

        foreach (var response in new[] { post, get })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("30", Assert.Single(response.Headers.GetValues("Retry-After")));
            Assert.False(response.Headers.Contains("X-Data-As-Of"));
        }
    }

    private static HttpRequestMessage Post(EdgeHost host, string path)
    {
        var request = host.Request(HttpMethod.Post, path, Lan);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return request;
    }

    [Fact]
    public async Task Nothing_but_the_five_reads_is_answered_offline_even_with_a_snapshot()
    {
        await using var rig = await Rig.StartAsync();
        await rig.Api.DisposeAsync();

        foreach (var (method, path) in new[]
        {
            ("POST", "/api/lan/consultations"),
            ("POST", "/api/lan/quotes"),
            ("POST", "/api/lan/appointments"),
            ("POST", "/api/car/appointments/length"),
            ("GET", "/api/lan/quotes/calculate"),
            ("POST", "/api/lan/availability"),
            ("GET", "/api/car/quotes/pricing"),
            ("POST", "/api/lan/quotes/pricing"),
            ("GET", "/api/lan/availability/extra"),
            ("GET", "/api/admin/lan/availability"),
            ("GET", "/api/lan/beacon"),
            ("HEAD", "/api/lan/availability?from=2026-11-24&to=2026-11-24&kind=survey"),
            ("PUT", "/api/lan/quotes/calculate"),
        })
        {
            var request = rig.Host.Request(new HttpMethod(method), path, Lan);
            if (method is "POST" or "PUT")
            {
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            }

            using var response = await rig.Host.Client.SendAsync(request);

            Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{method} {path} was {(int)response.StatusCode}");
            Assert.False(response.Headers.Contains("X-Data-As-Of"), $"{method} {path}");
        }
    }

    [Theory]
    [InlineData("/api/LAN/Availability")]
    [InlineData("/API/lan/availability")]
    [InlineData("/api/lan/availability/")]
    public async Task The_path_matches_the_way_the_apis_routing_does(string path)
    {
        await using var rig = await Rig.StartAsync();

        using var response = await rig.GetAsync(path + "?from=2026-11-24&to=2026-11-24&kind=survey");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task With_no_snapshot_and_no_api_the_five_reads_are_the_503_they_always_were()
    {
        await using var rig = await Rig.StartAsync(fetch: false);
        await rig.Api.DisposeAsync();

        foreach (var response in new[]
        {
            await rig.GetAsync(LanQuery),
            await rig.GetAsync("/api/lan/quotes/pricing"),
            await rig.PostAsync("/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":2}}"),
        })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("30", Assert.Single(response.Headers.GetValues("Retry-After")));
            Assert.False(response.Headers.Contains("X-Data-As-Of"));
        }
    }

    [Fact]
    public async Task A_snapshot_older_than_the_longest_age_is_not_used_and_the_request_is_forwarded_as_before()
    {
        await using var rig = await Rig.StartAsync(settings: new Dictionary<string, string?> { ["Edge:SnapshotMaxAge"] = "1.00:00:00" });
        using var fresh = await rig.GetAsync(LanQuery);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);

        rig.Time.SetUtcNow(Snaps.AsOf.AddDays(1).AddSeconds(1));
        await rig.Api.DisposeAsync();
        using var stale = await rig.GetAsync(LanQuery);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);
        Assert.False(stale.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task A_forward_that_cannot_connect_is_answered_from_the_snapshot_and_marks_the_api_down()
    {
        await using var rig = await Rig.StartAsync(down: false);
        await rig.Api.DisposeAsync();
        Assert.False(rig.Host.Health.IsDown);

        using var response = await rig.GetAsync(LanQuery);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Data-As-Of"));
        Assert.True(rig.Host.Health.IsDown);
    }

    [Fact]
    public async Task A_forward_that_fails_for_what_the_client_sent_does_not_mark_the_api_down()
    {
        await using var rig = await Rig.StartAsync(down: false);
        // A header value the outgoing request refuses (the proxy's request headers are ASCII only): the API was never asked.
        var request = rig.Host.Request(HttpMethod.Get, "/api/lan/consultations", Lan);
        request.Headers.TryAddWithoutValidation("X-Note", "caf\u00e9");

        using var response = await rig.Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(rig.Api.Forwarded);
        Assert.False(rig.Host.Health.IsDown);
    }

    [Fact]
    public async Task A_read_that_fails_for_what_the_client_sent_is_not_answered_from_the_snapshot_while_the_api_is_up()
    {
        await using var rig = await Rig.StartAsync(down: false);
        var request = rig.Host.Request(HttpMethod.Get, LanQuery, Lan);
        request.Headers.TryAddWithoutValidation("X-Note", "caf\u00e9");

        using var response = await rig.Host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.Contains("X-Data-As-Of"));
        Assert.Empty(rig.Api.Forwarded);
        Assert.False(rig.Host.Health.IsDown);
    }

    [Theory]
    [InlineData(ForwarderError.Request, true, false, true)]
    [InlineData(ForwarderError.Request, false, true, true)]
    [InlineData(ForwarderError.Request, false, false, false)]
    [InlineData(ForwarderError.RequestCanceled, false, true, true)]
    [InlineData(ForwarderError.RequestCanceled, false, false, false)]
    [InlineData(ForwarderError.RequestTimedOut, false, false, true)]
    [InlineData(ForwarderError.RequestBodyClient, false, false, false)]
    [InlineData(ForwarderError.ResponseHeaders, false, false, false)]
    public void Only_a_connection_that_could_not_be_made_or_a_timeout_falls_back_to_the_snapshot(
        ForwarderError error,
        bool refused,
        bool connectTimeout,
        bool fallsBack)
    {
        Exception? exception = null;
        if (refused)
        {
            exception = new HttpRequestException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
        }
        else if (connectTimeout)
        {
            exception = new HttpRequestException("x", new TimeoutException());
        }

        Assert.Equal(fallsBack, Proxy.ApiProxy.ApiDidNotAnswer(error, exception));
    }

    [Theory]
    [InlineData(System.Net.Sockets.SocketError.ConnectionRefused, true)]
    [InlineData(System.Net.Sockets.SocketError.HostUnreachable, true)]
    [InlineData(System.Net.Sockets.SocketError.NetworkUnreachable, true)]
    [InlineData(System.Net.Sockets.SocketError.ConnectionReset, false)]
    [InlineData(System.Net.Sockets.SocketError.ConnectionAborted, false)]
    [InlineData(System.Net.Sockets.SocketError.TimedOut, false)]
    [InlineData(System.Net.Sockets.SocketError.Shutdown, false)]
    public void Only_a_connection_that_could_not_be_made_counts_as_the_api_being_unreachable(System.Net.Sockets.SocketError error, bool unreachable)
    {
        var wrapped = new HttpRequestException("x", new IOException("y", new System.Net.Sockets.SocketException((int)error)));

        Assert.Equal(unreachable, Proxy.ApiProxy.CouldNotConnect(wrapped));
    }

    [Fact]
    public void A_failure_with_no_socket_in_it_is_not_unreachable()
    {
        Assert.False(Proxy.ApiProxy.CouldNotConnect(null));
        Assert.False(Proxy.ApiProxy.CouldNotConnect(new HttpRequestException("x")));
        Assert.False(Proxy.ApiProxy.CouldNotConnect(new TimeoutException()));
    }

    [Fact]
    public async Task A_calculate_whose_forward_fails_is_computed_from_the_body_that_was_buffered()
    {
        await using var rig = await Rig.StartAsync(down: false);
        await rig.Api.DisposeAsync();

        using var response = await rig.PostAsync("/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":3}}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(300m, json!["subtotal"]!.GetValue<decimal>());
        Assert.True(response.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task While_the_api_is_up_a_calculate_is_forwarded_with_its_whole_body_and_has_no_age_header()
    {
        await using var rig = await Rig.StartAsync(down: false);
        rig.Api.Other = async context =>
        {
            context.Response.Headers["X-Data-As-Of"] = "forged by the upstream";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"from\":\"api\"}");
        };

        using var response = await rig.PostAsync("/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":3}}");

        Assert.Equal("{\"from\":\"api\"}", await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("X-Data-As-Of"));
        var forwarded = Assert.Single(rig.Api.Forwarded);
        Assert.Equal("{\"runs\":{\"cat6\":3}}", forwarded.Body);
        Assert.Equal("POST", forwarded.Method);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_forwarded_whole_while_the_api_is_up()
    {
        await using var rig = await Rig.StartAsync(down: false);
        var body = "{\"runs\":{\"cat6\":3},\"pad\":\"" + new string('x', 40_000) + "\"}";

        using var response = await rig.PostAsync("/api/lan/quotes/calculate", body);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(body, Assert.Single(rig.Api.Forwarded).Body);
    }

    [Fact]
    public async Task An_upstream_age_header_is_removed_from_every_proxied_answer()
    {
        await using var rig = await Rig.StartAsync(down: false);
        rig.Api.Other = context =>
        {
            context.Response.Headers["X-Data-As-Of"] = "forged by the upstream";
            return Task.CompletedTask;
        };

        using var get = await rig.GetAsync("/api/lan/consultations");
        using var read = await rig.GetAsync(LanQuery);

        Assert.False(get.Headers.Contains("X-Data-As-Of"));
        Assert.False(read.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task The_recovery_of_the_api_sends_the_five_reads_to_it_again()
    {
        await using var rig = await Rig.StartAsync();
        using var offline = await rig.GetAsync(LanQuery);
        Assert.True(offline.Headers.Contains("X-Data-As-Of"));

        Assert.True(await rig.Host.Health.ProbeAsync(CancellationToken.None));
        rig.Api.Other = async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"live\":true}");
        };
        using var live = await rig.GetAsync(LanQuery);

        Assert.Equal("{\"live\":true}", await live.Content.ReadAsStringAsync());
        Assert.False(live.Headers.Contains("X-Data-As-Of"));
    }

    // Rate limits: the API's own, per client address, for offline answers only.
    [Fact]
    public async Task The_31st_offline_calculate_in_a_minute_from_one_address_is_the_apis_429_and_another_address_is_not_limited()
    {
        await using var rig = await Rig.StartAsync();
        const string Body = "{\"runs\":{\"cat6\":1}}";
        for (var i = 0; i < 30; i++)
        {
            using var ok = await rig.PostAsync("/api/lan/quotes/calculate", Body, remote: "203.0.113.50");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await rig.PostAsync("/api/lan/quotes/calculate", Body, remote: "203.0.113.50");
        using var other = await rig.PostAsync("/api/lan/quotes/calculate", Body, remote: "203.0.113.51");
        using var carToo = await rig.PostAsync("/api/car/quotes/calculate", "{}", Car, remote: "203.0.113.50");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        var problem = await limited.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("Too many calculation requests, please slow down.", problem!["detail"]!.GetValue<string>());
        Assert.Equal(429, problem["status"]!.GetValue<int>());
        Assert.True(int.Parse(Assert.Single(limited.Headers.GetValues("Retry-After"))) is >= 1 and <= 60);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, carToo.StatusCode);
    }

    [Fact]
    public async Task The_read_limit_is_shared_by_availability_and_the_price_list_but_not_by_the_calculates()
    {
        await using var rig = await Rig.StartAsync();
        for (var i = 0; i < 15; i++)
        {
            (await rig.GetAsync(LanQuery, remote: "203.0.113.60")).Dispose();
            (await rig.GetAsync("/api/lan/quotes/pricing", remote: "203.0.113.60")).Dispose();
        }

        using var limited = await rig.GetAsync("/api/lan/quotes/pricing", remote: "203.0.113.60");
        using var calculate = await rig.PostAsync("/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":1}}", remote: "203.0.113.60");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("Too many requests, please slow down.", (await limited.Content.ReadFromJsonAsync<JsonObject>())!["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, calculate.StatusCode);
    }

    [Fact]
    public async Task On_the_tunnel_listener_the_cloudflare_address_is_the_bucket()
    {
        await using var rig = await Rig.StartAsync();
        const string Body = "{\"runs\":{\"cat6\":1}}";
        for (var i = 0; i < 30; i++)
        {
            var request = rig.Host.Request(HttpMethod.Post, "/api/lan/quotes/calculate", Lan, remote: "127.0.0.1", localPort: EdgeHost.TunnelPort);
            request.Headers.TryAddWithoutValidation("CF-Connecting-IP", "198.51.100.20");
            request.Content = new StringContent(Body, Encoding.UTF8, "application/json");
            (await rig.Host.Client.SendAsync(request)).Dispose();
        }

        var again = rig.Host.Request(HttpMethod.Post, "/api/lan/quotes/calculate", Lan, remote: "127.0.0.1", localPort: EdgeHost.TunnelPort);
        again.Headers.TryAddWithoutValidation("CF-Connecting-IP", "198.51.100.20");
        again.Content = new StringContent(Body, Encoding.UTF8, "application/json");
        var someoneElse = rig.Host.Request(HttpMethod.Post, "/api/lan/quotes/calculate", Lan, remote: "127.0.0.1", localPort: EdgeHost.TunnelPort);
        someoneElse.Headers.TryAddWithoutValidation("CF-Connecting-IP", "198.51.100.21");
        someoneElse.Content = new StringContent(Body, Encoding.UTF8, "application/json");

        using var limited = await rig.Host.Client.SendAsync(again);
        using var free = await rig.Host.Client.SendAsync(someoneElse);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
    }

    [Fact]
    public async Task The_lan_listener_ignores_a_cloudflare_address_a_client_made_up()
    {
        await using var rig = await Rig.StartAsync();
        for (var i = 0; i < 30; i++)
        {
            var request = rig.Host.Request(HttpMethod.Get, "/api/lan/quotes/pricing", Lan, remote: "203.0.113.70");
            request.Headers.TryAddWithoutValidation("CF-Connecting-IP", "198.51.100." + (i + 1));
            (await rig.Host.Client.SendAsync(request)).Dispose();
        }

        var last = rig.Host.Request(HttpMethod.Get, "/api/lan/quotes/pricing", Lan, remote: "203.0.113.70");
        last.Headers.TryAddWithoutValidation("CF-Connecting-IP", "198.51.100.99");
        using var limited = await rig.Host.Client.SendAsync(last);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task A_calculate_with_a_missing_deposit_item_is_the_503_the_api_gives()
    {
        await using var rig = await Rig.StartAsync(Snaps.Sample(priceBook: Snaps.PriceBook(PriceCodes.DepositDrops)));

        using var response = await rig.PostAsync("/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":1}}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("Pricing isn't available right now. Please try again later.", problem!["detail"]!.GetValue<string>());
        Assert.True(response.Headers.Contains("X-Data-As-Of"));
    }

    // Parity with the real API for what it answers before it reads its database.
    public static TheoryData<string, string, string?, string?> Refusals() => new()
    {
        { "GET", "/api/lan/availability?from=2026-11-24&to=2026-11-24", null, null },
        { "GET", "/api/lan/availability?from=2026-11-24&to=2026-12-31&kind=survey", null, null },
        { "GET", "/api/lan/availability?from=nope&to=2026-11-24&kind=other", null, null },
        { "GET", "/api/car/availability?from=2026-11-24&to=2026-11-24&kind=survey", null, null },
        { "GET", "/api/car/availability?from=2026-11-24&to=2026-11-24&kind=car-install&durationMinutes=5", null, null },
        { "GET", "/api/lan/availability?from=0001-01-01&to=9999-12-31&kind=survey", null, null },
        { "GET", "/api/lan/availability?from=2026-11-24&from=2026-11-25&to=2026-11-25&kind=survey", null, null },
        { "POST", "/api/lan/quotes/calculate", "{not json", "application/json" },
        { "POST", "/api/lan/quotes/calculate", "{\"runs\":{\"cat6\":\"2\"}}", "application/json" },
        { "POST", "/api/lan/quotes/calculate", "[]", "application/json" },
        { "POST", "/api/lan/quotes/calculate", "null", "application/json" },
        { "POST", "/api/lan/quotes/calculate", "{}", "text/plain" },
        { "POST", "/api/lan/quotes/calculate", "{}", null },
        { "POST", "/api/car/quotes/calculate", "{\"vehicle\":", "application/json" },
        { "POST", "/api/car/quotes/calculate", "{}", "text/plain" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refused_request_has_the_status_and_the_problem_document_of_the_api(string method, string path, string? body, string? type)
    {
        using var api = new ApiParityHost();
        await using var rig = await Rig.StartAsync();

        var expected = api.Request(new HttpMethod(method), path);
        var actual = rig.Host.Request(new HttpMethod(method), path, path.Contains("/car/") ? Car : Lan);
        if (body is not null)
        {
            expected.Content = type is null ? new ByteArrayContent(Encoding.UTF8.GetBytes(body)) : new StringContent(body, Encoding.UTF8, type);
            actual.Content = type is null ? new ByteArrayContent(Encoding.UTF8.GetBytes(body)) : new StringContent(body, Encoding.UTF8, type);
        }

        using var fromApi = await api.Client.SendAsync(expected);
        using var fromEdge = await rig.Host.Client.SendAsync(actual);

        Assert.Equal(fromApi.StatusCode, fromEdge.StatusCode);
        Assert.Equal(fromApi.Content.Headers.ContentType?.ToString(), fromEdge.Content.Headers.ContentType?.ToString());
        AssertSameDocument(await fromApi.Content.ReadAsStringAsync(), await fromEdge.Content.ReadAsStringAsync());
        Assert.True(fromEdge.Headers.Contains("X-Data-As-Of"));
    }

    [Fact]
    public async Task A_body_over_32_kb_is_the_apis_413()
    {
        using var api = new ApiParityHost();
        await using var rig = await Rig.StartAsync();
        var body = "{\"runs\":{\"cat6\":1},\"pad\":\"" + new string('x', 33 * 1024) + "\"}";

        var expected = api.Request(HttpMethod.Post, "/api/lan/quotes/calculate");
        expected.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var fromApi = await api.Client.SendAsync(expected);
        using var fromEdge = await rig.PostAsync("/api/lan/quotes/calculate", body);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, fromApi.StatusCode);
        Assert.Equal(fromApi.StatusCode, fromEdge.StatusCode);
        AssertSameDocument(await fromApi.Content.ReadAsStringAsync(), await fromEdge.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_429_document_is_the_apis()
    {
        using var api = new ApiParityHost();
        await using var rig = await Rig.StartAsync();
        const string Path = "/api/lan/availability?from=2026-11-24&to=2026-11-24&kind=survey";
        HttpResponseMessage? fromApi = null;
        for (var i = 0; i < 31; i++)
        {
            fromApi?.Dispose();
            fromApi = await api.Client.SendAsync(api.Request(HttpMethod.Get, "/api/lan/availability?kind=survey"));
        }

        HttpResponseMessage? fromEdge = null;
        for (var i = 0; i < 31; i++)
        {
            fromEdge?.Dispose();
            fromEdge = await rig.GetAsync(Path, remote: "203.0.113.80");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, fromApi!.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, fromEdge!.StatusCode);
        Assert.Equal(fromApi.Content.Headers.ContentType?.ToString(), fromEdge.Content.Headers.ContentType?.ToString());
        AssertSameDocument(await fromApi.Content.ReadAsStringAsync(), await fromEdge.Content.ReadAsStringAsync());
        Assert.True(fromApi.Headers.Contains("Retry-After"));
        Assert.True(fromEdge.Headers.Contains("Retry-After"));
    }

    // The API's routing is what the edge's path match mirrors: the same paths reach the same endpoint.
    [Theory]
    [InlineData("/api/lan/availability", true)]
    [InlineData("/api/LAN/AVAILABILITY", true)]
    [InlineData("/api/lan/availability/", true)]
    [InlineData("/api/lan/availability//", false)]
    [InlineData("/api/lan//availability", false)]
    [InlineData("/api/lan/availability/x", false)]
    [InlineData("/api/lan/availabilit", false)]
    public async Task The_edge_matches_no_path_the_api_would_not(string path, bool apiRoutesIt)
    {
        using var api = new ApiParityHost();
        using var reached = await api.Client.SendAsync(api.Request(HttpMethod.Get, path + "?kind=survey"));
        var apiRoutes = reached.StatusCode == HttpStatusCode.BadRequest;
        Assert.Equal(apiRoutesIt, apiRoutes);

        var request = new DefaultHttpContext();
        request.Request.Method = "GET";
        request.Request.Path = path;
        var matched = OfflineReads.Match(request.Request) is not null;

        // The edge may match fewer paths than the API routes (they fall through to the proxy), never one the API does not.
        Assert.True(!matched || apiRoutes, path);
        if (apiRoutesIt)
        {
            Assert.True(matched, path);
        }
    }

    // The same document, `traceId` included: each side must carry one (the request's own, so the two values differ), and every other
    // member must be equal.
    private static void AssertSameDocument(string api, string edge)
    {
        var fromApi = JsonNode.Parse(api)!.AsObject();
        var fromEdge = JsonNode.Parse(edge)!.AsObject();
        Assert.False(string.IsNullOrEmpty(fromApi["traceId"]?.GetValue<string>()), "the API's document has a traceId");
        Assert.False(string.IsNullOrEmpty(fromEdge["traceId"]?.GetValue<string>()), "the edge's document has a traceId");
        fromApi.Remove("traceId");
        fromEdge.Remove("traceId");
        Assert.Equal(fromApi.ToJsonString(), fromEdge.ToJsonString());
    }
}
