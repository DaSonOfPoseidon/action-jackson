using System.Collections.Concurrent;
using System.Threading.RateLimiting;

namespace ActionJackson.Api.Platform;

// A rate-limit policy asked for by a filter, for a route that needs one on top of its group's. The rate-limiting middleware
// applies one policy per endpoint (the nearest one), so a route that names its own would lose the group's; this filter asks the
// same fixed window per client IP (RateLimitPolicies.Partition) after the group's limit has passed.
internal sealed class PolicyLimitFilter(string policy) : IEndpointFilter
{
    // One limiter per policy for the process, like the middleware's: the windows are in memory and there is one API instance.
    private static readonly ConcurrentDictionary<string, PartitionedRateLimiter<HttpContext>> Limiters = new();

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var limiter = Limiters.GetOrAdd(
            policy,
            name => PartitionedRateLimiter.Create<HttpContext, string>(request => RateLimitPolicies.Partition(name, request)));
        using var lease = await limiter.AcquireAsync(http, 1, http.RequestAborted);
        if (lease.IsAcquired)
        {
            return await next(context);
        }

        TimeSpan? wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : null;
        await RateLimitPolicies.WriteTooManyRequestsAsync(http, RateLimitPolicies.Get(policy).Detail, wait);
        return Results.Empty;
    }
}
