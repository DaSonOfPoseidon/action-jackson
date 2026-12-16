using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Primitives;

namespace ActionJackson.Edge.Platform;

// The names the edge and the API agree on. The API's copy is ActionJackson.Api.Platform.EdgeOptions; a test
// compares the two.
internal static class EdgeHeaders
{
    public const string Key = "X-Edge-Key";
    public const string ClientIp = "X-Client-IP";
    public const string ClientProto = "X-Client-Proto";
    public const string CfConnectingIp = "CF-Connecting-IP";

    // The visitor's country: Cloudflare's header in, the edge's own header out. The API's copy of the second name is
    // EdgeOptions.CountryHeader.
    public const string CfIpCountry = "CF-IPCountry";
    public const string ClientCountry = "X-Client-Country";

    // Tells the API a request is one the edge queued while the API was down and sends again (the instant it received it). The edge sets
    // it on a replay only; a client's own is dropped like the rest of the edge's headers. The API's copy of the name is
    // EdgeOptions.ReplayHeader.
    public const string Replay = "X-Edge-Replay";
    public const int MinKeyLength = 32;
}

internal static class ClientIp
{
    // A bare IPv4 or IPv6 address and nothing else: no list, port, brackets, scope id or whitespace.
    // IPAddress.TryParse alone accepts several of those (and short forms such as "1"), so the text is
    // checked first. This is a copy of ActionJackson.Api.Platform.ClientIp.TryParseBare: the edge cannot
    // reference the API, and a test feeds both copies the same inputs so they cannot drift.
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
}

// Decides the client address the edge tells the API about (invariant 1). The listener is told by the
// connection's local port, never by a header: the LAN port is untrusted and uses the connection's remote
// address; the tunnel port (cloudflared's, published to localhost only) may carry CF-Connecting-IP.
internal static class ClientIpSource
{
    // remote is the connection's remote address (null only where there is none). cfConnectingIp is every
    // CF-Connecting-IP value of the request: it counts only on the tunnel port, only when there is exactly one,
    // and only when it is one bare address (the API's own rule for X-Client-IP).
    public static IPAddress Resolve(IPAddress? remote, int localPort, int tunnelPort, StringValues cfConnectingIp)
    {
        if (localPort == tunnelPort
            && cfConnectingIp.Count == 1
            && ClientIp.TryParseBare(cfConnectingIp[0], out var forwarded))
        {
            return forwarded;
        }

        return remote ?? IPAddress.None;
    }

    // The X-Client-Proto value, told by the listener and never by a header: the tunnel port is cloudflared's, whose
    // public hostnames Cloudflare serves over https (TLS ends there), so the browser spoke https. The LAN port is
    // plain http, and says so.
    public static string Proto(int localPort, int tunnelPort) => localPort == tunnelPort ? "https" : "http";

    // The X-Client-Country value, or null for none. Cloudflare's CF-IPCountry counts only on the tunnel port (the one
    // listener whose headers Cloudflare set), only when there is exactly one value, and only when it is two ASCII
    // letters that are not "XX" (Cloudflare's unknown). "T1" (Tor) has a digit and so is never a country. The LAN
    // listener never has one: a client there could write any header it likes.
    public static string? Country(int localPort, int tunnelPort, StringValues cfIpCountry)
    {
        if (localPort != tunnelPort || cfIpCountry.Count != 1 || cfIpCountry[0] is not { Length: 2 } code)
        {
            return null;
        }

        if (!char.IsAsciiLetter(code[0]) || !char.IsAsciiLetter(code[1]))
        {
            return null;
        }

        var upper = code.ToUpperInvariant();
        return upper == "XX" ? null : upper;
    }

    // The X-Client-IP value: one bare address. An IPv4-mapped address goes out as IPv4, and a scope id
    // ("fe80::1%3") is dropped, because the API's parser rejects both a scope id and anything but one address.
    public static string Format(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            address = new IPAddress(address.GetAddressBytes());
        }

        return address.ToString();
    }
}
