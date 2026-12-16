using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Tests.Platform;

// X-Edge-Replay is the instant the edge received a request it queued while the API was down, and sent again. Like X-Client-IP
// it counts only on a request with exactly one valid X-Edge-Key, and is removed from the request either way. It must be one
// value of the form YYYY-MM-DDTHH:mm:ss(.1-7 digits)?Z that is a real instant and not more than 5 minutes after the API's clock.
public class EdgeReplayTrustTests
{
    private static readonly string Key = PlatformHost.NewKey();
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static void MapEcho(WebApplication app)
    {
        app.MapGet("/echo", (HttpContext context) => Results.Json(new
        {
            receivedAt = context.GetReplayReceivedAt(),
            header = context.Request.Headers.ContainsKey("X-Edge-Replay"),
        }));
        app.MapGet("/book", () => "booked").RequireRateLimiting(RateLimitPolicies.Booking);
        app.MapGet("/consult", () => "asked").RequireRateLimiting(RateLimitPolicies.ConsultationCreate);
        app.MapGet("/calc", () => "priced").RequireRateLimiting(RateLimitPolicies.QuoteCalculate);
    }

    private static Task<PlatformHost> StartAsync(string? key = null) =>
        PlatformHost.StartAsync(
            key ?? Key,
            MapEcho,
            builder =>
            {
                builder.Services.RemoveAll<TimeProvider>();
                builder.Services.AddSingleton<TimeProvider>(new ManualTime(Now));
            });

    private static async Task<DateTimeOffset?> ReceivedAtAsync(PlatformHost host, string? edgeKey, params string[] values)
    {
        using var request = host.Request(HttpMethod.Get, "/echo", edgeKey: edgeKey, clientIps: "198.51.100.7");
        if (values.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Edge-Replay", values);
        }

        using var response = await host.Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        // Whatever the answer, a later handler cannot read the raw header.
        Assert.False(body.GetProperty("header").GetBoolean());
        return body.GetProperty("receivedAt").ValueKind == JsonValueKind.Null ? null : body.GetProperty("receivedAt").GetDateTimeOffset();
    }

    [Theory]
    [InlineData("2026-12-14T11:59:30Z", 2026, 12, 14, 11, 59, 30, 0)]
    [InlineData("2026-12-14T11:59:30.5Z", 2026, 12, 14, 11, 59, 30, 5_000_000)]
    [InlineData("2026-12-14T11:59:30.1234567Z", 2026, 12, 14, 11, 59, 30, 1_234_567)]
    [InlineData("2026-12-14T11:59:30.123Z", 2026, 12, 14, 11, 59, 30, 1_230_000)]
    [InlineData("2026-12-14T12:05:00Z", 2026, 12, 14, 12, 5, 0, 0)]
    [InlineData("2020-02-29T00:00:00Z", 2020, 2, 29, 0, 0, 0, 0)]
    public async Task A_valid_key_with_a_utc_instant_is_a_replay_received_then(
        string text, int year, int month, int day, int hour, int minute, int second, int ticksOfSecond)
    {
        await using var host = await StartAsync();

        var received = await ReceivedAtAsync(host, Key, text);

        var expected = new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).AddTicks(ticksOfSecond);
        Assert.Equal(expected, received);
        Assert.Equal(TimeSpan.Zero, received!.Value.Offset);
    }

    [Theory]
    [InlineData("2026-12-14T12:05:01Z")]
    [InlineData("2026-12-14T12:05:00.0000001Z")]
    [InlineData("2027-01-01T00:00:00Z")]
    [InlineData("2026-12-14T11:59:30")]
    [InlineData("2026-12-14T11:59:30+00:00")]
    [InlineData("2026-12-14T06:59:30-05:00")]
    [InlineData("2026-12-14T11:59:30z")]
    [InlineData("2026-12-14t11:59:30Z")]
    [InlineData("2026-12-14 11:59:30Z")]
    [InlineData("2026-12-14T11:59Z")]
    [InlineData("2026-12-14T11:59:30.Z")]
    [InlineData("2026-12-14T11:59:30.12345678Z")]
    [InlineData("2026-12-14T11:59:60Z")]
    [InlineData("2026-12-14T24:00:00Z")]
    [InlineData("2026-02-30T11:59:30Z")]
    [InlineData("2026-13-14T11:59:30Z")]
    [InlineData("2026-12-14T11:59:30Z ")]
    [InlineData(" 2026-12-14T11:59:30Z")]
    [InlineData("2026-12-14T11:59:30Z\t")]
    [InlineData("26-12-14T11:59:30Z")]
    [InlineData("1765713570")]
    [InlineData("now")]
    [InlineData("")]
    [InlineData("٢٠٢٦-12-14T11:59:30Z")]
    public async Task A_valid_key_with_anything_but_a_real_utc_instant_not_far_ahead_is_not_a_replay(string text)
    {
        await using var host = await StartAsync();

        Assert.Null(await ReceivedAtAsync(host, Key, text));
    }

    [Fact]
    public async Task Two_values_are_not_a_replay()
    {
        await using var host = await StartAsync();

        Assert.Null(await ReceivedAtAsync(host, Key, "2026-12-14T11:59:30Z", "2026-12-14T11:59:31Z"));
        Assert.Null(await ReceivedAtAsync(host, Key, "2026-12-14T11:59:30Z, 2026-12-14T11:59:31Z"));
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_replay_without_a_valid_key_is_ignored(string? presented)
    {
        await using var host = await StartAsync();

        Assert.Null(await ReceivedAtAsync(host, presented, "2026-12-14T11:59:30Z"));
    }

    [Fact]
    public async Task A_replay_is_ignored_when_no_key_is_configured()
    {
        await using var host = await PlatformHost.StartAsync(
            null,
            MapEcho,
            builder =>
            {
                builder.Services.RemoveAll<TimeProvider>();
                builder.Services.AddSingleton<TimeProvider>(new ManualTime(Now));
            });

        Assert.Null(await ReceivedAtAsync(host, Key, "2026-12-14T11:59:30Z"));
    }

    [Fact]
    public async Task A_request_with_no_replay_header_is_not_one()
    {
        await using var host = await StartAsync();

        Assert.Null(await ReceivedAtAsync(host, Key));
    }

    // The public limits the edge already applied when it took the request in.
    [Theory]
    [InlineData("/book")]
    [InlineData("/consult")]
    public async Task A_trusted_replay_is_not_counted_by_the_booking_and_consultation_limits(string path)
    {
        await using var host = await StartAsync();

        for (var i = 0; i < 12; i++)
        {
            using var request = host.Request(HttpMethod.Get, path, edgeKey: Key, clientIps: "198.51.100.40");
            request.Headers.TryAddWithoutValidation("X-Edge-Replay", "2026-12-14T11:00:00Z");
            using var response = await host.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // The same client's own requests still have their whole budget.
        using var own = host.Request(HttpMethod.Get, path, edgeKey: Key, clientIps: "198.51.100.40");
        using var ownResponse = await host.Client.SendAsync(own);
        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
    }

    // No key and a wrong key share the connection's address as the bucket; a valid key with a replay that is not one (too far
    // ahead, or not an instant) uses the client address. Each is refused once its policy's limit is used up.
    [Theory]
    [InlineData("/book", 5, null, "2026-12-14T11:00:00Z")]
    [InlineData("/book", 5, "wrong-key", "2026-12-14T11:00:00Z")]
    [InlineData("/book", 5, "valid", "2026-12-14T12:05:01Z")]
    [InlineData("/book", 5, "valid", "not-an-instant")]
    [InlineData("/consult", 3, null, "2026-12-14T11:00:00Z")]
    [InlineData("/consult", 3, "wrong-key", "2026-12-14T11:00:00Z")]
    [InlineData("/consult", 3, "valid", "2026-12-14T12:05:01Z")]
    public async Task An_untrusted_replay_header_is_limited_like_any_request(string path, int permits, string? keyMode, string replay)
    {
        await using var host = await StartAsync();
        var key = keyMode == "valid" ? Key : keyMode;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < permits + 1; i++)
        {
            using var request = host.Request(HttpMethod.Get, path, remote: "192.0.2.77", edgeKey: key, clientIps: "198.51.100.41");
            request.Headers.TryAddWithoutValidation("X-Edge-Replay", replay);
            using var response = await host.Client.SendAsync(request);
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses.Take(permits), status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[permits]);
    }

    [Fact]
    public async Task A_calculate_is_limited_even_for_a_trusted_replay()
    {
        await using var host = await StartAsync();

        var last = HttpStatusCode.OK;
        for (var i = 0; i < 31; i++)
        {
            using var request = host.Request(HttpMethod.Get, "/calc", edgeKey: Key, clientIps: "198.51.100.42");
            request.Headers.TryAddWithoutValidation("X-Edge-Replay", "2026-12-14T11:00:00Z");
            using var response = await host.Client.SendAsync(request);
            last = response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public void The_partition_of_a_request_with_a_replay_feature_is_unlimited_only_for_the_two_write_policies()
    {
        var trusted = new DefaultHttpContext();
        trusted.Features.Set<IClientIpFeature>(new TestFeature(Now));
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPolicies.Partition("booking", context));
        for (var i = 0; i < 50; i++)
        {
            using var lease = limiter.AttemptAcquire(trusted);
            Assert.True(lease.IsAcquired);
        }

        using var calculate = PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPolicies.Partition("quote-calculate", context));
        var acquired = 0;
        for (var i = 0; i < 50; i++)
        {
            using var lease = calculate.AttemptAcquire(trusted);
            acquired += lease.IsAcquired ? 1 : 0;
        }

        Assert.Equal(30, acquired);
    }

    private sealed class TestFeature(DateTimeOffset replay) : IClientIpFeature
    {
        public IPAddress Address { get; } = IPAddress.Parse("198.51.100.99");

        public bool FromEdge => true;

        public string? Country => null;

        public DateTimeOffset? ReplayReceivedAt { get; } = replay;
    }
}
