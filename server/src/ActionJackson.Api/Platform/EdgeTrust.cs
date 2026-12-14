using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace ActionJackson.Api.Platform;

public sealed class EdgeOptions
{
    public const string Section = "Edge";
    public const int MinKeyLength = 32;
    public const string KeyHeader = "X-Edge-Key";
    public const string ClientIpHeader = "X-Client-IP";

    // The scheme the browser used. The edge sends it because the hop to the API is plain http (the tunnel and the
    // edge end TLS); only the value "https" on a request with a valid key counts (see EdgeTrustMiddleware).
    public const string ProtoHeader = "X-Client-Proto";

    // The visitor's country, two upper-case letters, from Cloudflare's CF-IPCountry. The edge sends it only for a
    // request that came through the tunnel, and never copies a client's own.
    public const string CountryHeader = "X-Client-Country";

    // A request the edge queued while this API was down and sends again: the value is the instant the edge received it (UTC, ISO 8601
    // with a Z). The edge sets it on a replay only and drops a client's own; here it counts only on a request with a valid key
    // (see EdgeTrustMiddleware).
    public const string ReplayHeader = "X-Edge-Replay";

    // Edge:Key (env Edge__Key). Blank trusts no forwarded header. There is deliberately no default.
    public string? Key { get; set; }

    // Throws when the key is set but too short to be a real secret. A blank key is allowed.
    public void Validate()
    {
        if (!string.IsNullOrWhiteSpace(Key) && Key.Length < MinKeyLength)
        {
            throw new InvalidOperationException(
                $"Edge:Key is set but shorter than {MinKeyLength} characters. Set it to a long random value " +
                "(openssl rand -hex 32) in the environment (Edge__Key); there is no default.");
        }
    }
}

// Decides the client IP, scheme, country and replay. X-Client-IP, X-Client-Proto, X-Client-Country and X-Edge-Replay count only on a request
// with exactly one valid X-Edge-Key. All five headers are removed from every request afterwards, so no later code can read the raw values.
// This replaces UseForwardedHeaders on purpose, which would trust X-Forwarded-For from anyone.
public sealed partial class EdgeTrustMiddleware(
    RequestDelegate next,
    IOptions<EdgeOptions> options,
    TimeProvider clock,
    ILogger<EdgeTrustMiddleware> logger)
{
    // How far ahead of this API's clock a replay's received time may be: a little clock difference between the Pi and the PC.
    internal static readonly TimeSpan ReplayClockSlack = TimeSpan.FromMinutes(5);

    // The key's hash, made once. Hashing both sides makes the comparison independent of length.
    private readonly byte[]? keyHash = string.IsNullOrWhiteSpace(options.Value.Key)
        ? null
        : SHA256.HashData(Encoding.UTF8.GetBytes(options.Value.Key));

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Request.Headers;
        var key = headers[EdgeOptions.KeyHeader];
        var forwarded = headers[EdgeOptions.ClientIpHeader];
        var proto = headers[EdgeOptions.ProtoHeader];
        var country = headers[EdgeOptions.CountryHeader];
        var replay = headers[EdgeOptions.ReplayHeader];
        headers.Remove(EdgeOptions.KeyHeader);
        headers.Remove(EdgeOptions.ClientIpHeader);
        headers.Remove(EdgeOptions.ProtoHeader);
        headers.Remove(EdgeOptions.CountryHeader);
        headers.Remove(EdgeOptions.ReplayHeader);

        var trusted = IsValidKey(key);
        if (!trusted && keyHash is not null && key.Count > 0)
        {
            // The presented value is never logged.
            logger.LogWarning("A request carried a wrong {Header}; its forwarded headers are ignored.", EdgeOptions.KeyHeader);
        }

        var address = context.Connection.RemoteIpAddress ?? IPAddress.None;
        string? clientCountry = null;
        DateTimeOffset? replayReceivedAt = null;
        if (trusted)
        {
            if (forwarded.Count == 1 && ClientIp.TryParseBare(forwarded[0], out var parsed))
            {
                address = parsed;
            }
            else
            {
                logger.LogWarning("A request with a valid edge key had a missing or invalid {Header}; using the connection address.", EdgeOptions.ClientIpHeader);
            }

            // The browser's https, told by the edge: the hop to here is plain http, and the framework refuses to
            // issue a Secure antiforgery cookie on an http request. Only exactly one "https" counts, and only with
            // a valid key; anything else leaves the real scheme. Secure is never turned off to get around this.
            if (proto.Count == 1 && string.Equals(proto[0], Uri.UriSchemeHttps, StringComparison.Ordinal))
            {
                context.Request.Scheme = Uri.UriSchemeHttps;
            }

            clientCountry = ClientCountryOf(country);
            replayReceivedAt = ReplayReceivedAtOf(replay, clock.GetUtcNow());
        }

        context.Features.Set<IClientIpFeature>(new ClientIpFeature(address, trusted, clientCountry, replayReceivedAt));
        return next(context);
    }

    // Exactly one value of two letters A-Z, and not "XX" (Cloudflare's unknown). The edge has checked the same, so
    // anything else here is a bug or a forgery by something holding the key: it is ignored, never stored.
    private static string? ClientCountryOf(StringValues presented)
    {
        if (presented.Count != 1 || presented[0] is not { Length: 2 } code)
        {
            return null;
        }

        return char.IsAsciiLetterUpper(code[0]) && char.IsAsciiLetterUpper(code[1]) && code != "XX" ? code : null;
    }

    // Exactly one value of the form YYYY-MM-DDTHH:mm:ss(.1-7 digits)?Z that is a real instant and not more than five minutes after the
    // clock. Anything else is not a replay: the request is then an ordinary one (and limited like one), never an error.
    internal static DateTimeOffset? ReplayReceivedAtOf(StringValues presented, DateTimeOffset now)
    {
        if (presented.Count != 1 || presented[0] is not { } text || !ReplayShape().IsMatch(text))
        {
            return null;
        }

        if (!DateTimeOffset.TryParseExact(
                text,
                ReplayFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var received))
        {
            return null;
        }

        return received <= now + ReplayClockSlack ? received : null;
    }

    private static readonly string[] ReplayFormats =
    [
        "yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'",
        .. Enumerable.Range(1, 7).Select(digits => "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'" + new string('f', digits) + "'Z'"),
    ];

    // ASCII digits only ([0-9], never \d, which matches other scripts' digits), and nothing before or after: no space, no line end.
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReplayShape();

    private bool IsValidKey(StringValues presented)
    {
        if (keyHash is null || presented.Count != 1 || string.IsNullOrEmpty(presented[0]))
        {
            return false;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(presented[0]!));
        return CryptographicOperations.FixedTimeEquals(hash, keyHash);
    }
}
