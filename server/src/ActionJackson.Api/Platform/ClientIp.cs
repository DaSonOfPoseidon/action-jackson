using System.Net;
using System.Net.Sockets;

namespace ActionJackson.Api.Platform;

// The client address the rest of the API sees. Only EdgeTrustMiddleware sets it.
public interface IClientIpFeature
{
    IPAddress Address { get; }

    // True when the address came from X-Client-IP on a request that carried the valid edge key.
    bool FromEdge { get; }

    // The visitor's country, two upper-case letters, only from X-Client-Country on a request with a valid edge key.
    // Null when there is none, and always null for a request that did not come through the edge.
    string? Country { get; }

    // When the edge received this request, from X-Edge-Replay: set only on a request with a valid edge key whose header is exactly one
    // well-formed UTC instant, not more than five minutes ahead of the API's clock. Null for every other request, which is not a replay.
    DateTimeOffset? ReplayReceivedAt { get; }
}

internal sealed record ClientIpFeature(IPAddress Address, bool FromEdge, string? Country, DateTimeOffset? ReplayReceivedAt) : IClientIpFeature;

public static class ClientIp
{
    // The address as a rate-limit bucket key (Core's, which the edge's offline limiter uses too).
    public static string PartitionKey(IPAddress address) => ActionJackson.Core.Http.RatePolicies.PartitionKey(address);

    // A bare IPv4 or IPv6 address and nothing else: no list, port, brackets, scope id or whitespace.
    // IPAddress.TryParse alone accepts several of those (and short forms such as "1"), so the text is
    // checked first.
    public static bool TryParseBare(string? value, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrEmpty(value) || value.Length > 45)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c) && c is not ('.' or ':'))
            {
                return false;
            }
        }

        var v6 = value.Contains(':');
        if (!v6 && value.Count(c => c == '.') != 3)
        {
            return false;
        }

        if (!IPAddress.TryParse(value, out var parsed))
        {
            return false;
        }

        // A literal with a colon must be IPv6, and one without must be IPv4.
        if (v6 != (parsed.AddressFamily == AddressFamily.InterNetworkV6))
        {
            return false;
        }

        address = parsed;
        return true;
    }

    // The client address of this request, never null. Without the edge middleware that is the connection's
    // remote address, and without that IPAddress.None. The raw headers are never read here.
    public static IPAddress GetClientIp(this HttpContext context) =>
        context.Features.Get<IClientIpFeature>()?.Address
        ?? context.Connection.RemoteIpAddress
        ?? IPAddress.None;

    // Whether this request carried exactly one valid X-Edge-Key: the one test of "this is the edge, or something that holds its key".
    // False without the middleware, and for every request when Edge:Key is not set. Never read from a header.
    public static bool IsFromEdge(this HttpContext context) =>
        context.Features.Get<IClientIpFeature>()?.FromEdge == true;

    // The visitor's country, or null (a request with no valid edge key, no header, or one that is not a known
    // two-letter code). It is an approximation from the CDN, never a stored address.
    public static string? GetClientCountry(this HttpContext context) =>
        context.Features.Get<IClientIpFeature>()?.Country;

    // When the edge received this request, if it is a replay the edge sent after the API was down (see IClientIpFeature), else null.
    // Never read from a header: a request without a valid edge key is never a replay.
    public static DateTimeOffset? GetReplayReceivedAt(this HttpContext context) =>
        context.Features.Get<IClientIpFeature>()?.ReplayReceivedAt;
}
