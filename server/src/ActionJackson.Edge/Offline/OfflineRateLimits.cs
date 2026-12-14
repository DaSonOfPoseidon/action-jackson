using System.Net;
using System.Threading.RateLimiting;
using ActionJackson.Core.Http;

namespace ActionJackson.Edge.Offline;

// The API's own rate limits (Core's RatePolicies: the same numbers and sentences), applied to the answers the edge gives while the API
// is down. A fixed window per client address, one bucket for each address under each policy, as the API's limiter has them. The
// proxy applies none of its own: a forwarded request is limited by the API. The limiters live in memory (an idle bucket is dropped).
internal sealed class OfflineRateLimits : IDisposable
{
    private readonly Dictionary<string, PartitionedRateLimiter<string>> limiters;

    public OfflineRateLimits(params string[] policies) =>
        limiters = policies.ToDictionary(
            name => name,
            name =>
            {
                var policy = RatePolicies.Get(name);
                return PartitionedRateLimiter.Create<string, string>(key =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        key,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = policy.PermitLimit,
                            Window = policy.Window,
                            QueueLimit = 0,
                            AutoReplenishment = true,
                        }));
            });

    // Takes one permit of the client's bucket under the policy. When there is none, `retryAfter` is the wait, if the limiter knows it.
    public bool TryAcquire(string policy, IPAddress client, out TimeSpan? retryAfter)
    {
        using var lease = limiters[policy].AttemptAcquire(RatePolicies.PartitionKey(client));
        retryAfter = !lease.IsAcquired && lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : null;
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        foreach (var limiter in limiters.Values)
        {
            limiter.Dispose();
        }
    }
}
