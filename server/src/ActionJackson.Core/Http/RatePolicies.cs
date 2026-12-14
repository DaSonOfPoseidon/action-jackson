using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ActionJackson.Core.Http;

// One named rate limit: a fixed window per client IP, and the sentence of the 429 that refuses a request over it.
public sealed record RatePolicy(string Name, int PermitLimit, TimeSpan Window, string Detail);

// The numbers of the named rate-limit policies, at the numbers the Express API used (fixed windows, one bucket per client IP). They live
// here once: the API's limiter (Api/Platform/RateLimitPolicies) and the edge's, which applies two of them to its offline answers, read
// this list, so the two cannot disagree about a limit or its sentence.
public static class RatePolicies
{
    public const string ConsultationCreate = "consultation-create";
    public const string QuoteCreate = "quote-create";
    public const string QuoteCalculate = "quote-calculate";
    public const string CatalogRead = "catalog-read";
    public const string Booking = "booking";
    public const string Upload = "upload";
    public const string Download = "download";
    public const string Admin = "admin";
    public const string Beacon = "beacon";

    public static IReadOnlyList<RatePolicy> All { get; } =
    [
        new(ConsultationCreate, 3, TimeSpan.FromMinutes(15), "Too many consultation requests from this IP, please try again in 15 minutes."),
        new(QuoteCreate, 3, TimeSpan.FromMinutes(15), "Too many quote requests from this IP, please try again in 15 minutes."),
        new(QuoteCalculate, 30, TimeSpan.FromMinutes(1), "Too many calculation requests, please slow down."),
        new(CatalogRead, 30, TimeSpan.FromMinutes(1), "Too many requests, please slow down."),
        new(Booking, 5, TimeSpan.FromMinutes(15), "Too many scheduling requests from this IP, please try again later."),
        new(Upload, 20, TimeSpan.FromMinutes(15), "Too many file uploads. Please try again later."),
        new(Download, 100, TimeSpan.FromMinutes(5), "Too many download requests. Please try again later."),
        new(Admin, 100, TimeSpan.FromMinutes(15), "Too many admin requests. Please try again later."),
        new(Beacon, 60, TimeSpan.FromMinutes(1), "Too many requests, please slow down."),
    ];

    // The sentence of a 429 from a limiter that has no policy of its own.
    public const string UnknownPolicyDetail = "Too many requests. Please try again later.";

    public static RatePolicy Get(string name) =>
        All.FirstOrDefault(policy => policy.Name == name)
        ?? throw new ArgumentException($"No rate-limit policy named '{name}'.", nameof(name));

    // The address as a rate-limit bucket key. An IPv4-mapped IPv6 address is its IPv4 form, and any other IPv6 address is cut to its
    // /64, so one host cannot rotate through a whole /64 for fresh buckets.
    public static string PartitionKey(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString();
    }

    // The Retry-After header of a 429: the wait in whole seconds, rounded up, at least 1.
    public static string RetryAfterSeconds(TimeSpan wait) =>
        Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
