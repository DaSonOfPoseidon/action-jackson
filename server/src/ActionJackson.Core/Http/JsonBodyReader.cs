using System.Text.Json;
using System.Text.RegularExpressions;

namespace ActionJackson.Core.Http;

// Why a request body was refused: the status and, for a 400 about a value, the messages keyed by JSON path (a validation problem);
// otherwise the one sentence of a problem document. The API and the edge each turn it into the same two ASP.NET results
// (Results.ValidationProblem and Results.Problem), so the 400, 413 and 415 documents are the same wherever the body was read.
public sealed record BodyProblem(int Status, string Detail, IReadOnlyDictionary<string, string[]>? Errors = null);

// Reads a request body as JSON the way the public endpoints need: at most 32 KB (an endpoint with a larger honest body names its own
// limit, bounded all the same), whatever the server and the client's headers say, and every failure is a BodyProblem, never an
// exception. The reading is over plain values (the content type text, the declared length, a stream), so the API's
// endpoints and the edge's offline answers run one copy of it.
public static partial class JsonBodyReader
{
    public const int MaxBytes = 32 * 1024;

    // Strict numbers: a count of "2" or 2.5 is a wrong type, not a 2. Unknown members are skipped.
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task<(T? Value, BodyProblem? Failure)> ReadAsync<T>(
        string? contentType,
        long? contentLength,
        Stream body,
        CancellationToken cancellationToken,
        int maxBytes = MaxBytes,
        bool allowPlainText = false)
        where T : class
    {
        var (bytes, failure) = await ReadBytesAsync(contentType, contentLength, body, cancellationToken, maxBytes, allowPlainText);
        return failure is not null ? (null, failure) : Parse<T>(bytes);
    }

    // The raw body, at most 32 KB (or maxBytes), for an endpoint that also needs the exact bytes (to hash them or to forward them).
    // Parse reads the same bytes as JSON.
    public static async Task<(ReadOnlyMemory<byte> Body, BodyProblem? Failure)> ReadBytesAsync(
        string? contentType,
        long? contentLength,
        Stream body,
        CancellationToken cancellationToken,
        int maxBytes = MaxBytes,
        bool allowPlainText = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (!IsJson(contentType) && !(allowPlainText && IsPlainText(contentType)))
        {
            return (default, new BodyProblem(
                415,
                allowPlainText
                    ? "Send the request as application/json or text/plain."
                    : "Send the request as application/json."));
        }

        if (contentLength > maxBytes)
        {
            return (default, TooLarge(maxBytes));
        }

        // One byte more than the limit is enough to know it is exceeded, whatever the length header said
        // (a chunked body has none).
        var buffer = new byte[maxBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        return length > maxBytes ? (default, TooLarge(maxBytes)) : (buffer.AsMemory(0, length), null);
    }

    // application/json, or any type with the +json suffix (application/ld+json), with or without parameters: the rule of ASP.NET's
    // HasJsonContentType, which a test of the API compares this with.
    public static bool IsJson(string? contentType) =>
        MediaTypeOf(contentType) is { } type
        && (type.Equals("application/json", StringComparison.OrdinalIgnoreCase) || HasJsonSuffix(type));

    // text/plain, with or without a charset. navigator.sendBeacon with a string body sends it, and a page can send it
    // without a CORS preflight; the body is JSON all the same.
    public static bool IsPlainText(string? contentType) =>
        MediaTypeOf(contentType)?.Equals("text/plain", StringComparison.OrdinalIgnoreCase) == true;

    private static string? MediaTypeOf(string? contentType) =>
        System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var parsed) ? parsed.MediaType : null;

    // A subtype with a "+json" suffix: "application/ld+json".
    private static bool HasJsonSuffix(string mediaType)
    {
        var slash = mediaType.IndexOf('/', StringComparison.Ordinal);
        var subtype = slash < 0 ? string.Empty : mediaType[(slash + 1)..];
        var plus = subtype.LastIndexOf('+');
        return plus >= 0 && subtype[(plus + 1)..].Equals("json", StringComparison.OrdinalIgnoreCase);
    }

    public static (T? Value, BodyProblem? Failure) Parse<T>(ReadOnlyMemory<byte> body)
        where T : class
    {
        try
        {
            // Syntax first: after this, any JsonException is about a value of a known member, and its path
            // names only members of the contract.
            using var document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (null, Invalid("body", "The request body is not valid JSON."));
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(body.Span, Options);
            return value is null
                ? (null, Invalid("body", "A JSON object is required."))
                : (value, null);
        }
        catch (JsonException e)
        {
            var path = SafePath(e.Path);
            return path == "body"
                ? (null, Invalid("body", "A JSON object is required."))
                : (null, Invalid(path, "This value has the wrong type or format."));
        }
    }

    // The 400 for a body or value that cannot be read: one entry, keyed by the JSON path.
    private static BodyProblem Invalid(string path, string message) =>
        new(400, message, new Dictionary<string, string[]> { [path] = [message] });

    private static BodyProblem TooLarge(int maxBytes) =>
        new(413, $"The request body is larger than {maxBytes / 1024} KB.");

    // "$.runs.cat6" becomes "runs.cat6", "$.a.b[1]" "a.b[1]". Anything else, the bare root included, is "body".
    private static string SafePath(string? path) =>
        path is not null && path.Length > 2 && path.Length <= 120 && JsonPath().IsMatch(path)
            ? path[(path[1] == '.' ? 2 : 1)..]
            : "body";

    [GeneratedRegex(@"^\$(\.[A-Za-z][A-Za-z0-9]*|\[[0-9]{1,3}\])+$", RegexOptions.CultureInvariant)]
    private static partial Regex JsonPath();
}
