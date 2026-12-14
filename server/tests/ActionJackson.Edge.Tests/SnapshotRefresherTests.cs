using System.Net;
using System.Net.Http.Json;
using System.Text;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ActionJackson.Edge.Tests;

public class SnapshotRefresherTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(EdgeHost Host, Snaps.Backend Api)> StartAsync(
        EdgeSnapshot? snapshot = null,
        IDictionary<string, string?>? settings = null,
        bool background = false,
        DataDir? data = null)
    {
        var api = await Snaps.Backend.StartAsync(snapshot);
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, settings, background: background, data: data);
        return (host, api);
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }

    // Moves the fake clock a step at a time until the condition holds: a timer made after an Advance waits for the next one, so one
    // Advance can come before the loop has made its timer.
    internal static async Task<bool> AdvanceUntilAsync(FakeTimeProvider time, TimeSpan step, Func<bool> condition, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            time.Advance(step);
            await Task.Delay(50);
        }

        return condition();
    }

    [Fact]
    public async Task The_fetch_sends_exactly_one_edge_key_and_no_client_address()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        var result = await host.Refresher.RefreshAsync(None);

        Assert.Equal(RefreshResult.Taken, result);
        var request = Assert.Single(api.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/internal/edge/snapshot", request.Path);
        Assert.Equal(host.Key, Assert.Single(request.Headers["X-Edge-Key"]));
        Assert.False(request.Has("X-Client-IP"));
        Assert.False(request.Has("Cookie"));
        Assert.Equal(Snaps.AsOf, host.Snapshots.Current!.AsOf);
    }

    [Theory]
    [InlineData(404, "application/json", "{}")]
    [InlineData(500, "application/json", "{}")]
    [InlineData(200, "text/plain", "{}")]
    [InlineData(200, "application/json", "not json")]
    [InlineData(200, "application/json", "{\"version\":1}")]
    public async Task An_answer_that_is_not_a_good_snapshot_keeps_the_one_held(int status, string type, string body)
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        await host.Refresher.RefreshAsync(None);
        api.Snapshot = async context =>
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = type;
            await context.Response.WriteAsync(body);
        };

        var result = await host.Refresher.RefreshAsync(None);

        Assert.Equal(RefreshResult.Failed, result);
        Assert.Equal(Snaps.AsOf, host.Snapshots.Current!.AsOf);
    }

    [Fact]
    public async Task A_snapshot_the_contract_refuses_is_logged_without_its_text_or_the_key()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        api.Text = () => "{\"version\":1,\"secret-looking-value\":\"abc\"}";

        var result = await host.Refresher.RefreshAsync(None);

        Assert.Equal(RefreshResult.Failed, result);
        Assert.Null(host.Snapshots.Current);
        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Warning);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("secret-looking-value") || line.Message.Contains(host.Key));
    }

    [Fact]
    public async Task An_answer_over_the_limit_is_refused_by_its_length_or_by_the_bytes_that_arrive()
    {
        var (host, api) = await StartAsync(settings: new Dictionary<string, string?> { ["Edge:SnapshotMaxBytes"] = "65536" });
        await using var _ = host;
        await using var __ = api;
        var padded = Snaps.Sample().ToJson() + new string(' ', 70_000);

        // The length is declared.
        api.Text = () => padded;
        Assert.Equal(RefreshResult.Failed, await host.Refresher.RefreshAsync(None));
        Assert.Null(host.Snapshots.Current);

        // The length is not (chunked): counted as the bytes come.
        api.Snapshot = async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(padded.Substring(0, 40_000));
            await context.Response.Body.FlushAsync();
            await context.Response.WriteAsync(padded.Substring(40_000));
        };
        Assert.Equal(RefreshResult.Failed, await host.Refresher.RefreshAsync(None));
        Assert.Null(host.Snapshots.Current);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("over 65536 bytes"));
    }

    [Fact]
    public async Task A_fetch_that_sends_its_headers_and_then_stalls_fails_when_the_time_is_up_and_keeps_the_snapshot()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        await host.Refresher.RefreshAsync(None);
        var release = new TaskCompletionSource();
        api.Snapshot = async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"version\":1,");
            await context.Response.Body.FlushAsync();
            await release.Task;
        };
        host.Refresher.FetchTimeout = TimeSpan.FromSeconds(1);
        var started = DateTime.UtcNow;

        var result = await host.Refresher.RefreshAsync(None);

        Assert.Equal(RefreshResult.Failed, result);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(0.8), TimeSpan.FromSeconds(6));
        Assert.Equal(Snaps.AsOf, host.Snapshots.Current!.AsOf);
        release.SetResult();
    }

    [Fact]
    public async Task A_newer_snapshot_replaces_the_held_one_and_an_older_one_arriving_later_does_not()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        await host.Refresher.RefreshAsync(None);
        var newer = Snaps.Sample(asOf: Snaps.AsOf.AddMinutes(10));
        api.Text = () => newer.ToJson();

        Assert.Equal(RefreshResult.Taken, await host.Refresher.RefreshAsync(None));
        Assert.Equal(newer.AsOf, host.Snapshots.Current!.AsOf);

        api.Text = () => Snaps.Sample().ToJson();
        Assert.Equal(RefreshResult.Kept, await host.Refresher.RefreshAsync(None));
        Assert.Equal(newer.AsOf, host.Snapshots.Current!.AsOf);
    }

    [Fact]
    public async Task A_snapshot_from_the_apis_future_is_refused_and_logged()
    {
        var time = new FakeTimeProvider(Snaps.AsOf);
        var api = await Snaps.Backend.StartAsync(Snaps.Sample(asOf: Snaps.AsOf.AddDays(30)));
        await using var _ = api;
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time);

        Assert.Equal(RefreshResult.Failed, await host.Refresher.RefreshAsync(None));

        Assert.Null(host.Snapshots.Current);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("from the future"));
    }

    [Fact]
    public async Task A_new_host_on_the_same_folder_answers_from_the_stored_snapshot_with_the_api_down_from_the_start()
    {
        using var data = new DataDir();
        var (first, api) = await StartAsync(data: data);
        await first.Refresher.RefreshAsync(None);
        await first.DisposeAsync();
        await api.DisposeAsync();

        var time = new FakeTimeProvider(Snaps.AsOf.AddHours(2));
        await using var second = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), FakeApi.ClosedUrl(), time: time, data: data);
        second.Health.MarkDown();

        var response = await second.GetAsync("/api/lan/availability?from=2026-11-24&to=2026-11-24&kind=survey", "lan.actionjacksoninstalls.com");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2026-11-23T18:00:00.0000000Z", Assert.Single(response.Headers.GetValues("X-Data-As-Of")));
    }

    [Fact]
    public async Task The_key_is_never_logged_and_a_failed_fetch_logs_only_a_type()
    {
        var api = await Snaps.Backend.StartAsync();
        var url = api.Url;
        await api.DisposeAsync();
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), url);

        var result = await host.Refresher.RefreshAsync(None);

        Assert.Equal(RefreshResult.Failed, result);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(host.Key) || line.Message.Contains(url));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("HttpRequestException"));
    }

    [Fact]
    public async Task The_loop_fetches_at_start_and_every_interval()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var api = await Snaps.Backend.StartAsync();
        await using var _ = api;
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: true);

        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 1));
        Assert.True(await AdvanceUntilAsync(time, TimeSpan.FromMinutes(5), () => api.SnapshotFetches >= 2));
        Assert.True(await AdvanceUntilAsync(time, TimeSpan.FromMinutes(5), () => api.SnapshotFetches >= 3));
    }

    [Fact]
    public async Task A_burst_of_requests_is_one_fetch_in_flight_and_one_more()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var api = await Snaps.Backend.StartAsync();
        await using var _ = api;
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: true);
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 1));
        await Task.Delay(200);

        var gate = new TaskCompletionSource();
        api.Gate = gate.Task;
        host.Refresher.RequestRefresh();
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 2));
        for (var i = 0; i < 10; i++)
        {
            host.Refresher.RequestRefresh();
        }

        gate.SetResult();
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 3));
        await Task.Delay(400);

        Assert.Equal(3, api.SnapshotFetches);
    }

    [Fact]
    public async Task A_refused_fetch_never_stops_the_loop()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var api = await Snaps.Backend.StartAsync();
        await using var _ = api;
        api.Text = () => "garbage";
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: true);
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 1));

        api.Text = () => Snaps.Sample().ToJson();

        Assert.True(await AdvanceUntilAsync(time, TimeSpan.FromMinutes(5), () => host.Snapshots.Current is not null));
    }

    // A forwarded write the API answered with a 2xx asks for a fresh snapshot; nothing else does.
    [Theory]
    [InlineData("POST", "/api/lan/consultations", 201, true)]
    [InlineData("PATCH", "/api/admin/lan/quotes/12345678", 200, true)]
    [InlineData("DELETE", "/api/admin/lan/availability/blackouts/2026-12-25", 204, true)]
    [InlineData("POST", "/api/lan/consultations", 400, false)]
    [InlineData("POST", "/api/lan/consultations", 500, false)]
    [InlineData("POST", "/api/lan/beacon", 204, false)]
    [InlineData("POST", "/api/car/beacon", 204, false)]
    [InlineData("POST", "/api/lan/quotes/calculate", 200, false)]
    [InlineData("POST", "/api/car/appointments/length", 200, false)]
    [InlineData("POST", "/api/admin/lan/quotes/12345678/calculate", 200, false)]
    [InlineData("GET", "/api/lan/consultations", 200, false)]
    [InlineData("OPTIONS", "/api/lan/consultations", 204, false)]
    public async Task A_write_the_api_accepted_triggers_a_refresh_and_nothing_else_does(string method, string path, int status, bool refreshed)
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var api = await Snaps.Backend.StartAsync();
        await using var _ = api;
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: true);
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 1));
        await Task.Delay(200);
        api.Other = context =>
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        };

        var request = host.Request(new HttpMethod(method), path, "lan.actionjacksoninstalls.com");
        if (method is "POST" or "PATCH" or "DELETE")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(status, (int)response.StatusCode);
        if (refreshed)
        {
            Assert.True(await WaitForAsync(() => api.SnapshotFetches == 2));
        }
        else
        {
            await Task.Delay(500);
            Assert.Equal(1, api.SnapshotFetches);
        }
    }

    [Fact]
    public async Task Ten_writes_in_a_burst_make_at_most_two_fetches()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var api = await Snaps.Backend.StartAsync();
        await using var _ = api;
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: true);
        Assert.True(await WaitForAsync(() => api.SnapshotFetches == 1));
        await Task.Delay(200);
        var gate = new TaskCompletionSource();
        api.Gate = gate.Task;
        api.Other = context =>
        {
            context.Response.StatusCode = 201;
            return Task.CompletedTask;
        };

        // A request message is sent once: build one for each.
        var sent = Enumerable.Range(0, 10)
            .Select(_ => host.Client.SendAsync(host.Request(HttpMethod.Post, "/api/lan/consultations", "lan.actionjacksoninstalls.com")))
            .ToList();
        await Task.WhenAll(sent);
        gate.SetResult();
        await Task.Delay(600);

        Assert.InRange(api.SnapshotFetches, 2, 3);
    }
}
