using System.Diagnostics;
using System.Reflection;
using ActionJackson.Api.Platform;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Tests.Platform;

public class HybridCacheTests
{
    private static ServiceProvider Build(string? redis)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Redis"] = redis })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.None));
        services.AddPlatformCache(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task The_redis_connection_is_tried_once_so_the_first_call_pays_one_timeout_not_three()
    {
        // StackExchange.Redis repeats the initial connect ConnectRetry times (default 3), and each attempt may wait the
        // whole ConnectTimeout. The first cache call waits for that connect, so with the default a request could
        // block for 3 * 2 s while Redis is down (issue #43: a first call took 6.003 s).
        await using var provider = Build("127.0.0.1:1,password=not-a-real-secret");

        var options = provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value.ConfigurationOptions!;

        Assert.Equal(1, options.ConnectRetry);
        Assert.Equal(CacheSetup.RedisTimeoutMs, options.ConnectTimeout);
    }

    [Fact]
    public async Task An_unreachable_redis_still_returns_the_factory_value_within_one_connect_timeout_and_headroom_per_call()
    {
        // Nothing listens on port 1.
        await using var provider = Build("127.0.0.1:1,password=not-a-real-secret");
        // The point is that a request never waits on Redis for long. Resolving the cache starts the connect (the
        // background tag read uses it), so the clock starts before that. The connect is tried once (ConnectRetry is 1,
        // checked by the test above), so it takes one ConnectTimeout at most, and the read and the write after it fail
        // at once (FailFast backlog). 2 s of headroom is for a loaded machine: under heavy CPU load the first call
        // took 2.1 s at worst. A connect retried twice (4 s) or three times (6 s) does not fit in the limit.
        var limit = TimeSpan.FromMilliseconds(CacheSetup.RedisTimeoutMs) + TimeSpan.FromSeconds(2);

        var firstClock = Stopwatch.StartNew();
        var cache = provider.GetRequiredService<HybridCache>();
        var first = await cache.GetOrCreateAsync("k1", _ => ValueTask.FromResult("value-1"));
        var firstTook = firstClock.Elapsed;
        var otherClock = Stopwatch.StartNew();
        var other = await cache.GetOrCreateAsync("k2", _ => ValueTask.FromResult("value-2"));
        var otherTook = otherClock.Elapsed;

        Assert.Equal("value-1", first);
        Assert.Equal("value-2", other);
        Assert.True(firstTook < limit, $"first call took {firstTook}, limit {limit}");
        Assert.True(otherTook < limit, $"second call took {otherTook}, limit {limit}");
    }

    [Fact]
    public async Task An_unreachable_redis_leaves_l1_serving_once_the_startup_tag_read_has_failed()
    {
        await using var provider = Build("127.0.0.1:1,password=not-a-real-secret");
        var cache = provider.GetRequiredService<HybridCache>();

        // With an L2, HybridCache reads the tag-invalidation time ("*") from Redis in the background, started when the
        // cache is built. While that read is pending, L1 entries count as valid; when it fails, the cache sets the
        // time to "now" and every entry created before that moment is invalid. An entry read twice can therefore be
        // served from L1 once and then be fetched again, so "one L1 hit was seen" does not mean the read is over.
        // The signal is the read itself: wait for it to settle (the library cuts it off after 4 s).
        var read = StartupTagRead(cache);
        var invalidatedAt = await read.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(invalidatedAt > 0, "the startup tag read was expected to fail and mark everything before it invalid");

        // From here on the property is deterministic: an entry is created after the failure, so a miss costs the
        // factory once, then L1 answers.
        var calls = 0;
        var first = await cache.GetOrCreateAsync("k1", _ =>
        {
            calls++;
            return ValueTask.FromResult("value-1");
        });
        var second = await cache.GetOrCreateAsync("k1", _ =>
        {
            calls++;
            return ValueTask.FromResult("value-1-again");
        });

        Assert.Equal("value-1", first);
        Assert.Equal("value-1", second);
        Assert.Equal(1, calls);
    }

    // The task of HybridCache's read of the "*" tag-invalidation time. It has no public handle, so this reads the
    // private field of the library's cache; a rename in a new version fails here, naming the field.
    private static Task<long> StartupTagRead(HybridCache cache)
    {
        const string field = "_globalInvalidateTimestamp";
        var found = cache.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(found is not null, $"{cache.GetType()} has no field {field}: update this test for the new HybridCache");
        return Assert.IsAssignableFrom<Task<long>>(found.GetValue(cache));
    }

    [Fact]
    public async Task The_unreachable_case_really_goes_through_the_redis_cache()
    {
        // Guards the test above against passing because Redis was never wired in.
        await using var provider = Build("127.0.0.1:1");

        var distributed = provider.GetRequiredService<IDistributedCache>();

        Assert.StartsWith("RedisCache", distributed.GetType().Name);
        await Assert.ThrowsAnyAsync<Exception>(() => distributed.GetAsync("probe"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Without_redis_the_cache_runs_on_l1_only(string? redis)
    {
        await using var provider = Build(redis);
        var cache = provider.GetRequiredService<HybridCache>();
        var calls = 0;

        var first = await cache.GetOrCreateAsync("k", _ =>
        {
            calls++;
            return ValueTask.FromResult("v");
        });
        var second = await cache.GetOrCreateAsync("k", _ =>
        {
            calls++;
            return ValueTask.FromResult("v2");
        });

        Assert.Null(provider.GetService<IDistributedCache>());
        Assert.Equal("v", first);
        Assert.Equal("v", second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_malformed_redis_connection_string_stops_startup_without_echoing_it()
    {
        const string bad = "redis:6379,password=hunter2,abortConnect=maybe-not-a-bool";

        var error = Assert.ThrowsAny<Exception>(() => Build(bad));

        Assert.DoesNotContain("hunter2", error.ToString());
        Assert.Contains("ConnectionStrings:Redis", error.Message);
    }

    [Fact]
    public async Task The_platform_registers_the_cache()
    {
        await using var host = await PlatformHost.StartAsync(PlatformHost.NewKey());

        Assert.NotNull(host.Services.GetService<HybridCache>());
    }
}
