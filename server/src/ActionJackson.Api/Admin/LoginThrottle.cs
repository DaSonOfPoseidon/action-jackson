namespace ActionJackson.Api.Admin;

// The limit on failed sign-ins: three per client address in a fixed 15-minute window, and only failures count.
// A success neither counts nor resets, so a patient guesser cannot launder the count with a login of their own.
//
// A caller asks first (TryBegin) and says how it went: Fail, or nothing for a success or an error. An attempt
// that has begun and not ended counts as a failure for the next caller, so a burst of parallel requests cannot all pass
// a check that none of them has paid into yet: at most MaxFailures attempts run at a time per address.
//
// It lives in memory, as the platform's other limiters do (one API instance). The table is bounded: entries of a
// finished window are dropped, and at MaxTracked addresses the least recently used one makes room for a new one.
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 3;
    public const int MaxTracked = 10_000;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    // How long a refusal that is only about attempts still running tells the caller to wait.
    private static readonly TimeSpan RunningRetry = TimeSpan.FromSeconds(1);

    // Entries of a finished window are looked for at most this often, besides when the table is full.
    private static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private DateTimeOffset lastPrune = time.GetUtcNow();

    // How many addresses are tracked now.
    internal int Tracked
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    // The attempt, or null when this address is over the limit; then retryAfter is how long to wait.
    public Attempt? TryBegin(string key, out TimeSpan retryAfter)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            if (now - lastPrune >= PruneEvery)
            {
                Prune(now);
            }

            var entry = entries.TryGetValue(key, out var found) ? found : new Entry();
            if (entry.WindowStart is { } start && now - start >= Window)
            {
                // The window is over: its failures are forgiven.
                entry = entry with { WindowStart = null, Failures = 0 };
            }

            if (entry.Failures + entry.Running >= MaxFailures)
            {
                entries[key] = entry with { Touched = now };
                retryAfter = entry.WindowStart is { } windowStart
                    ? Max(windowStart + Window - now, RunningRetry)
                    : RunningRetry;
                return null;
            }

            if (!entries.ContainsKey(key))
            {
                MakeRoom(now);
            }

            entries[key] = entry with { Running = entry.Running + 1, Touched = now };
        }

        retryAfter = TimeSpan.Zero;
        return new Attempt(this, key);
    }

    private void End(string key, bool failed)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            if (!entries.TryGetValue(key, out var entry))
            {
                // Evicted while it ran: a failure still counts, in a window that starts now.
                if (failed)
                {
                    MakeRoom(now);
                    entries[key] = new Entry { Failures = 1, WindowStart = now, Touched = now };
                }

                return;
            }

            var running = Math.Max(0, entry.Running - 1);
            if (failed)
            {
                var start = entry.WindowStart is { } open && now - open < Window ? open : now;
                var failures = entry.WindowStart == start ? entry.Failures + 1 : 1;
                entries[key] = entry with { Running = running, Failures = failures, WindowStart = start, Touched = now };
            }
            else if (running == 0 && (entry.Failures == 0 || entry.WindowStart is null))
            {
                // Nothing left to remember.
                entries.Remove(key);
            }
            else
            {
                entries[key] = entry with { Running = running, Touched = now };
            }
        }
    }

    // Called with the lock held, before a new key is added: at the ceiling, drop the windows that are over, and
    // if that is not enough the entry untouched for longest.
    private void MakeRoom(DateTimeOffset now)
    {
        if (entries.Count < MaxTracked)
        {
            return;
        }

        Prune(now);
        if (entries.Count >= MaxTracked)
        {
            entries.Remove(entries.MinBy(pair => pair.Value.Touched).Key);
        }
    }

    // Called with the lock held: forgets every address with nothing running and no failure in the current window.
    private void Prune(DateTimeOffset now)
    {
        lastPrune = now;
        foreach (var (key, entry) in entries.ToList())
        {
            if (entry.Running == 0 && (entry.WindowStart is null || now - entry.WindowStart.Value >= Window))
            {
                entries.Remove(key);
            }
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private readonly record struct Entry
    {
        public DateTimeOffset? WindowStart { get; init; }

        public int Failures { get; init; }

        public int Running { get; init; }

        public DateTimeOffset Touched { get; init; }
    }

    // One sign-in attempt that was let through. Dispose ends it; Fail first, if the credentials were wrong.
    public sealed class Attempt : IDisposable
    {
        private readonly LoginThrottle owner;
        private readonly string key;
        private bool failed;
        private bool ended;

        internal Attempt(LoginThrottle owner, string key)
        {
            this.owner = owner;
            this.key = key;
        }

        public void Fail() => failed = true;

        public void Dispose()
        {
            if (ended)
            {
                return;
            }

            ended = true;
            owner.End(key, failed);
        }
    }
}
