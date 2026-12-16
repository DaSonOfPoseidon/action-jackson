using System.Security.Cryptography;
using System.Text;

namespace ActionJackson.Core.Offline;

// The optional Idempotency-Key of a write that must not happen twice (a booking retried by the browser, or by the edge's offline
// queue), the rules both the API and the edge apply to it, once. The key is untrusted input: one UUID or a 400.
public static class IdempotencyKeys
{
    public const string Header = "Idempotency-Key";

    // Set by the API on an answer taken from a stored receipt instead of work done again.
    public const string ReplayedHeader = "Idempotent-Replayed";

    public const string BadKeyMessage = "The Idempotency-Key header must be one UUID.";
    public const string MissingKeyMessage = "A replayed request needs an Idempotency-Key header.";
    public const string DifferentRequestMessage = "This idempotency key was used for a different request.";

    // The key of the request, from the values of its Idempotency-Key header: no header is no key and is valid, and anything that is not
    // one UUID in its hyphenated form (a second header, an empty value, braces, no hyphens) is not valid. The key is kept lower-case, so
    // 0F8F... and 0f8f... are one key.
    public static KeyRead Read(IReadOnlyList<string?> values)
    {
        if (values.Count == 0)
        {
            return new KeyRead(null, true);
        }

        var text = values.Count == 1 ? values[0] : null;
        return text is { Length: 36 } && Guid.TryParseExact(text, "D", out var key)
            ? new KeyRead(key.ToString("D"), true)
            : new KeyRead(null, false);
    }

    // SHA-256, in lower-case hex, of the endpoint and the raw request body (not the parsed JSON, so a changed byte is a different request).
    public static string Hash(string endpoint, ReadOnlySpan<byte> body)
    {
        var endpointBytes = Encoding.UTF8.GetBytes(endpoint);
        var input = new byte[endpointBytes.Length + 1 + body.Length];
        endpointBytes.CopyTo(input, 0);
        input[endpointBytes.Length] = 0;
        body.CopyTo(input.AsSpan(endpointBytes.Length + 1));
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    // The endpoint text that is hashed for a site's consultation request and booking: the receipt stores it, so a key used for another
    // endpoint or site is told apart.
    public static string ConsultationEndpoint(Site site) => $"POST /api/{site.Schema()}/consultations";

    public static string AppointmentEndpoint(Site site) => $"POST /api/{site.Schema()}/appointments";
}

// What IdempotencyKeys.Read found: Valid is false when the header was present and not one UUID. Key is null with no header, and when not Valid.
public readonly record struct KeyRead(string? Key, bool Valid);
