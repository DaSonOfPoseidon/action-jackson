using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;

namespace ActionJackson.Api.Tests.Admin;

// The failed-login throttle on its own, driven by a clock the test moves. No host, no database.
public class LoginThrottleTests
{
    private readonly ManualTime time = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    private LoginThrottle Throttle() => new(time);

    private static void Fail(LoginThrottle throttle, string key)
    {
        using var attempt = throttle.TryBegin(key, out _) ?? throw new InvalidOperationException("The attempt was refused.");
        attempt.Fail();
    }

    [Fact]
    public void Three_failures_block_the_fourth_attempt()
    {
        var throttle = Throttle();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            Fail(throttle, "203.0.113.1");
        }

        var attempt = throttle.TryBegin("203.0.113.1", out var retryAfter);

        Assert.Null(attempt);
        Assert.Equal(LoginThrottle.Window, retryAfter);
    }

    [Fact]
    public void Two_failures_do_not_block()
    {
        var throttle = Throttle();
        Fail(throttle, "203.0.113.1");
        Fail(throttle, "203.0.113.1");

        using var attempt = throttle.TryBegin("203.0.113.1", out _);

        Assert.NotNull(attempt);
    }

    [Fact]
    public void The_retry_time_counts_down_from_the_first_failure_and_a_refused_attempt_does_not_extend_it()
    {
        var throttle = Throttle();
        for (var i = 0; i < 3; i++)
        {
            Fail(throttle, "k");
            time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Null(throttle.TryBegin("k", out var first));
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(throttle.TryBegin("k", out var second));

        // The window began at the first failure, 3 minutes before the first refusal.
        Assert.Equal(TimeSpan.FromMinutes(12), first);
        Assert.Equal(TimeSpan.FromMinutes(7), second);
    }

    [Fact]
    public void The_window_ends_after_fifteen_minutes_and_not_before()
    {
        var throttle = Throttle();
        for (var i = 0; i < 3; i++)
        {
            Fail(throttle, "k");
        }

        time.Advance(LoginThrottle.Window - TimeSpan.FromSeconds(1));
        Assert.Null(throttle.TryBegin("k", out _));

        time.Advance(TimeSpan.FromSeconds(2));
        using var again = throttle.TryBegin("k", out _);
        Assert.NotNull(again);
    }

    [Fact]
    public void After_the_window_a_new_failure_starts_a_new_window_of_its_own()
    {
        var throttle = Throttle();
        for (var i = 0; i < 3; i++)
        {
            Fail(throttle, "k");
        }

        time.Advance(LoginThrottle.Window + TimeSpan.FromSeconds(1));
        Fail(throttle, "k");
        Fail(throttle, "k");

        var third = throttle.TryBegin("k", out _);
        Assert.NotNull(third);
        third!.Fail();
        third.Dispose();
        Assert.Null(throttle.TryBegin("k", out var retryAfter));
        Assert.Equal(LoginThrottle.Window, retryAfter);
    }

    [Fact]
    public void One_address_never_affects_another()
    {
        var throttle = Throttle();
        for (var i = 0; i < 3; i++)
        {
            Fail(throttle, "203.0.113.1");
        }

        using var other = throttle.TryBegin("203.0.113.2", out _);

        Assert.NotNull(other);
    }

    [Fact]
    public void Successes_neither_count_nor_reset()
    {
        var throttle = Throttle();
        for (var i = 0; i < 10; i++)
        {
            using var success = throttle.TryBegin("k", out _);
            Assert.NotNull(success);
        }

        Fail(throttle, "k");
        Fail(throttle, "k");
        using (var success = throttle.TryBegin("k", out _))
        {
            // Allowed, and ending in a success: the two failures stay two.
            Assert.NotNull(success);
        }

        var third = throttle.TryBegin("k", out _);
        Assert.NotNull(third);
        third!.Fail();
        third.Dispose();
        Assert.Null(throttle.TryBegin("k", out _));
    }

    [Fact]
    public void Attempts_in_flight_count_against_the_limit_so_a_parallel_burst_cannot_get_past_it()
    {
        var throttle = Throttle();
        var running = new List<LoginThrottle.Attempt>();
        for (var i = 0; i < 3; i++)
        {
            running.Add(throttle.TryBegin("k", out _)!);
        }

        // Nothing has failed yet, and a fourth at the same moment is already refused.
        Assert.All(running, attempt => Assert.NotNull(attempt));
        Assert.Null(throttle.TryBegin("k", out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);

        // Ending in success frees the place.
        running[0].Dispose();
        using var next = throttle.TryBegin("k", out _);
        Assert.NotNull(next);
        foreach (var attempt in running.Skip(1))
        {
            attempt.Dispose();
        }
    }

    [Fact]
    public void An_attempt_that_ends_without_a_verdict_counts_as_nothing_and_a_double_dispose_is_harmless()
    {
        var throttle = Throttle();
        for (var i = 0; i < 5; i++)
        {
            var attempt = throttle.TryBegin("k", out _);
            Assert.NotNull(attempt);
            attempt!.Dispose();
            attempt.Dispose();
        }

        using var again = throttle.TryBegin("k", out _);
        Assert.NotNull(again);
    }

    [Fact]
    public void A_failure_is_counted_once_however_often_it_is_marked()
    {
        var throttle = Throttle();
        using (var attempt = throttle.TryBegin("k", out _))
        {
            attempt!.Fail();
            attempt.Fail();
        }

        Fail(throttle, "k");

        // Two failures, not three: the third attempt is still allowed.
        using var third = throttle.TryBegin("k", out _);
        Assert.NotNull(third);
    }

    [Fact]
    public void Entries_of_a_finished_window_are_dropped_and_the_table_has_a_ceiling()
    {
        var throttle = Throttle();
        for (var i = 0; i < 50; i++)
        {
            Fail(throttle, $"old-{i}");
        }

        Assert.Equal(50, throttle.Tracked);

        time.Advance(LoginThrottle.Window + TimeSpan.FromMinutes(2));
        Fail(throttle, "new");
        Assert.Equal(1, throttle.Tracked);

        // A flood of distinct addresses cannot make it grow past the ceiling.
        for (var i = 0; i < LoginThrottle.MaxTracked + 500; i++)
        {
            Fail(throttle, $"flood-{i}");
        }

        Assert.True(throttle.Tracked <= LoginThrottle.MaxTracked);
    }

    [Fact]
    public void An_address_that_was_evicted_starts_from_nothing_and_an_attempt_that_outlives_its_entry_is_harmless()
    {
        var throttle = Throttle();
        var survivor = throttle.TryBegin("first", out _);
        for (var i = 0; i < LoginThrottle.MaxTracked + 10; i++)
        {
            Fail(throttle, $"flood-{i}");
        }

        survivor!.Fail();
        survivor.Dispose();

        Assert.True(throttle.Tracked <= LoginThrottle.MaxTracked);
    }
}
