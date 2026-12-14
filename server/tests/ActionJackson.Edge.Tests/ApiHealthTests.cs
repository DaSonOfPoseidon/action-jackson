using ActionJackson.Edge.Offline;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace ActionJackson.Edge.Tests;

public class ApiHealthTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(EdgeHost Host, Snaps.Backend Api)> StartAsync(TimeProvider? time = null, bool background = false)
    {
        var api = await Snaps.Backend.StartAsync();
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), api.Url, time: time, background: background);
        return (host, api);
    }

    [Fact]
    public async Task A_fresh_edge_is_up_until_its_first_probe_says_otherwise()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        Assert.False(host.Health.IsDown);
    }

    [Fact]
    public async Task A_200_with_db_ok_is_up()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        Assert.True(await host.Health.ProbeAsync(None));
        Assert.False(host.Health.IsDown);
        var probe = Assert.Single(api.Requests);
        Assert.Equal("/healthz", probe.Path);
        Assert.False(probe.Has("X-Edge-Key"));
    }

    [Theory]
    [InlineData(503, "{\"status\":\"degraded\",\"db\":\"down\"}")]
    [InlineData(200, "{\"status\":\"degraded\",\"db\":\"down\"}")]
    [InlineData(200, "{\"status\":\"ok\"}")]
    [InlineData(200, "{\"db\":\"OK\"}")]
    [InlineData(200, "{\"db\":true}")]
    [InlineData(200, "[\"db\",\"ok\"]")]
    [InlineData(200, "ok")]
    [InlineData(200, "")]
    [InlineData(500, "{\"db\":\"ok\"}")]
    [InlineData(404, "{\"db\":\"ok\"}")]
    [InlineData(204, "")]
    public async Task Anything_but_a_200_with_db_ok_is_down(int status, string body)
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        api.HealthStatus = status;
        api.HealthBody = body;

        Assert.False(await host.Health.ProbeAsync(None));
        Assert.True(host.Health.IsDown);
    }

    [Fact]
    public async Task An_answer_over_four_kilobytes_is_down()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        api.HealthBody = "{\"db\":\"ok\",\"pad\":\"" + new string('x', 5000) + "\"}";

        Assert.False(await host.Health.ProbeAsync(None));
    }

    [Fact]
    public async Task A_refused_connection_is_down()
    {
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), FakeApi.ClosedUrl());

        Assert.False(await host.Health.ProbeAsync(None));
        Assert.True(host.Health.IsDown);
    }

    [Fact]
    public async Task An_answer_that_never_comes_is_down_after_three_seconds()
    {
        var release = new TaskCompletionSource();
        await using var hung = await FakeApi.StartAsync(async _ => await release.Task);
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), hung.Url);
        var started = DateTime.UtcNow;

        Assert.False(await host.Health.ProbeAsync(None));

        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(8));
        release.SetResult();
    }

    [Fact]
    public async Task An_answer_that_sends_its_headers_and_then_stalls_is_down_when_the_time_is_up()
    {
        var release = new TaskCompletionSource();
        await using var hung = await FakeApi.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"db\":");
            await context.Response.Body.FlushAsync();
            await release.Task;
        });
        await using var host = await EdgeHost.StartAsync(new WebRoot().WithSites("lan"), hung.Url);
        host.Health.ProbeTimeout = TimeSpan.FromSeconds(1);
        var started = DateTime.UtcNow;

        Assert.False(await host.Health.ProbeAsync(None));

        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(0.8), TimeSpan.FromSeconds(6));
        release.SetResult();
    }

    [Fact]
    public async Task One_good_probe_after_down_marks_up_and_asks_for_a_fresh_snapshot()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var (host, api) = await StartAsync(time, background: true);
        await using var _ = host;
        await using var __ = api;
        await WaitAsync(() => api.SnapshotFetches == 1);
        api.HealthStatus = 503;
        api.HealthBody = "{\"status\":\"degraded\",\"db\":\"down\"}";
        Assert.False(await host.Health.ProbeAsync(None));
        Assert.True(host.Health.IsDown);
        Assert.Equal(1, api.SnapshotFetches);

        api.HealthStatus = 200;
        api.HealthBody = "{\"status\":\"ok\",\"db\":\"ok\"}";
        Assert.True(await host.Health.ProbeAsync(None));

        Assert.False(host.Health.IsDown);
        await WaitAsync(() => api.SnapshotFetches == 2);
        Assert.Equal(2, api.SnapshotFetches);
    }

    [Fact]
    public async Task A_probe_that_stays_good_never_asks_for_a_snapshot()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var (host, api) = await StartAsync(time, background: true);
        await using var _ = host;
        await using var __ = api;
        await WaitAsync(() => api.SnapshotFetches == 1);

        for (var i = 0; i < 3; i++)
        {
            Assert.True(await host.Health.ProbeAsync(None));
        }

        await Task.Delay(300);
        Assert.Equal(1, api.SnapshotFetches);
    }

    [Fact]
    public async Task The_loop_probes_at_start_and_every_interval()
    {
        var time = new FakeTimeProvider(Snaps.AsOf.AddMinutes(1));
        var (host, api) = await StartAsync(time, background: true);
        await using var _ = host;
        await using var __ = api;

        await WaitAsync(() => api.Probes == 1);
        Assert.True(await SnapshotRefresherTests.AdvanceUntilAsync(time, TimeSpan.FromSeconds(10), () => api.Probes >= 2));
        api.HealthStatus = 503;
        Assert.True(await SnapshotRefresherTests.AdvanceUntilAsync(time, TimeSpan.FromSeconds(10), () => host.Health.IsDown));

        Assert.True(host.Health.IsDown);
        Assert.True(api.Probes >= 3);
    }

    [Fact]
    public async Task Marking_down_by_hand_is_undone_by_the_next_good_probe()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        host.Health.MarkDown();
        Assert.True(host.Health.IsDown);
        Assert.True(await host.Health.ProbeAsync(None));

        Assert.False(host.Health.IsDown);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && !condition())
        {
            await Task.Delay(20);
        }

        Assert.True(condition(), "Timed out waiting for the edge's background work.");
    }
}
