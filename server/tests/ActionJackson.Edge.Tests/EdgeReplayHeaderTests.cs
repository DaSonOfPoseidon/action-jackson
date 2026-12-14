using ActionJackson.Edge.Platform;
using ApiEdgeOptions = ActionJackson.Api.Platform.EdgeOptions;

namespace ActionJackson.Edge.Tests;

// X-Edge-Replay tells the API that a request is one the edge queued while the API was down. The API trusts it on a request with
// the edge's key, and the edge adds that key to everything it forwards, so a client's own copy must never get through.
public class EdgeReplayHeaderTests
{
    private const string Lan = "lan.actionjacksoninstalls.com";

    private static async Task<(EdgeHost Host, FakeApi Api)> StartAsync()
    {
        var api = await FakeApi.StartAsync();
        var host = await EdgeHost.StartAsync(new WebRoot().WithSites("main", "lan"), api.Url);
        return (host, api);
    }

    [Fact]
    public void The_header_name_matches_the_apis() =>
        Assert.Equal(ApiEdgeOptions.ReplayHeader, EdgeHeaders.Replay);

    [Theory]
    [InlineData("203.0.113.9", EdgeHost.LanPort)]
    [InlineData("172.18.0.1", EdgeHost.TunnelPort)]
    public async Task A_client_sent_replay_header_never_reaches_the_api(string remote, int port)
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;

        foreach (var name in new[] { "X-Edge-Replay", "x-edge-replay", "X-EDGE-REPLAY" })
        {
            var request = host.Request(HttpMethod.Post, "/api/lan/consultations", Lan, remote: remote, localPort: port);
            request.Headers.TryAddWithoutValidation(name, "2026-12-14T11:59:30Z");
            request.Headers.TryAddWithoutValidation("Idempotency-Key", "0f8fad5b-d9cb-469f-a165-70867728950e");
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

            await host.Client.SendAsync(request);

            Assert.False(api.Last.Has("X-Edge-Replay"), $"{name} reached the API");
            // The rest of the request still goes through, with the edge's own key.
            Assert.True(api.Last.Has("X-Edge-Key"));
            Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", api.Last.Header("Idempotency-Key"));
        }
    }

    [Fact]
    public async Task Several_client_sent_replay_values_are_all_dropped()
    {
        var (host, api) = await StartAsync();
        await using var _ = host;
        await using var __ = api;
        var request = host.Request(HttpMethod.Get, "/api/lan/x", Lan, remote: "203.0.113.9", localPort: EdgeHost.LanPort);
        request.Headers.TryAddWithoutValidation("X-Edge-Replay", ["2026-12-14T11:59:30Z", "2026-12-14T11:59:31Z"]);

        await host.Client.SendAsync(request);

        Assert.False(api.Last.Has("X-Edge-Replay"));
    }
}
