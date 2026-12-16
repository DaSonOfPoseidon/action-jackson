using System.Threading.RateLimiting;
using ActionJackson.Core.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ActionJackson.Api.Platform;

// The named rate-limit policies, at the numbers the Express API used (fixed windows, one bucket per client
// IP). Each endpoint attaches its policy with RequireRateLimiting(name). There is no global limiter and
// nothing on /healthz. The limiters live in memory: there is one API instance. The failed-login limit is not
// one of these: it counts failures only, which a fixed-window limiter cannot, so it is Admin/LoginThrottle.
public static class RateLimitPolicies
{
    public const string ConsultationCreate = RatePolicies.ConsultationCreate;
    public const string QuoteCreate = RatePolicies.QuoteCreate;
    public const string QuoteCalculate = RatePolicies.QuoteCalculate;
    public const string CatalogRead = RatePolicies.CatalogRead;
    public const string Booking = RatePolicies.Booking;
    public const string Upload = RatePolicies.Upload;
    public const string Download = RatePolicies.Download;
    public const string Admin = RatePolicies.Admin;
    public const string Beacon = RatePolicies.Beacon;

    // The numbers and sentences are Core's (RatePolicies), which the edge's offline answers read too.
    public static IReadOnlyList<RatePolicy> All => RatePolicies.All;

    public static RatePolicy Get(string name) => RatePolicies.Get(name);

    // The partition for one request under one policy: a fixed window per client IP. This is the function the
    // limiter calls, public so a test can drive the limiter with it directly.
    //
    // A replay from the edge that the edge's own limits already counted at intake (per client IP, as the request first came in) is
    // not limited again for the two public writes it queues, consultations and bookings: after an outage the whole queue arrives
    // from one address, and it would be refused for the rest of the window. Only a request the middleware found to carry a valid key
    // and a well-formed replay time is one; an untrusted X-Edge-Replay is removed before this runs and changes nothing.
    public static RateLimitPartition<string> Partition(string policyName, HttpContext context)
    {
        var policy = Get(policyName);
        if (policyName is ConsultationCreate or Booking && context.GetReplayReceivedAt() is not null)
        {
            return RateLimitPartition.GetNoLimiter("replay");
        }

        return RateLimitPartition.GetFixedWindowLimiter(
            ClientIp.PartitionKey(context.GetClientIp()),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = policy.Window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    }

    public static IServiceCollection AddPlatformRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            foreach (var policy in All)
            {
                options.AddPolicy(policy.Name, context => Partition(policy.Name, context));
            }

            options.OnRejected = RejectAsync;
        });

    // 429 as a problem document with the legacy sentence, and Retry-After in whole seconds, rounded up.
    private static ValueTask RejectAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var http = rejected.HttpContext;
        var name = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        var detail = All.FirstOrDefault(policy => policy.Name == name)?.Detail ?? RatePolicies.UnknownPolicyDetail;
        TimeSpan? wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : null;
        return WriteTooManyRequestsAsync(http, detail, wait);
    }

    // The one way a request is refused as too frequent, for the limiters above and for the failed-login throttle:
    // a 429 problem document with this detail, and Retry-After when the wait is known.
    internal static async ValueTask WriteTooManyRequestsAsync(HttpContext http, string detail, TimeSpan? retryAfter)
    {
        if (retryAfter is { } wait)
        {
            http.Response.Headers.RetryAfter = RatePolicies.RetryAfterSeconds(wait);
        }

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too Many Requests",
                Detail = detail,
            },
        });
    }
}
