using ActionJackson.Core.Http;

namespace ActionJackson.Api.Business;

// Reads a request body as JSON the way the public endpoints need: at most 32 KB (an endpoint with a larger honest
// body names its own limit, bounded all the same), whatever the server and
// the client's headers say, and every failure is a 4xx problem document, never an exception. A body
// the model binder would reject (and, in Development, throw on) is answered here instead, the same in
// every environment.
//
// The reading is Core's (JsonBodyReader), which the edge's offline answers use too; this turns its BodyProblem into the API's
// results.
internal static class JsonBody
{
    public const int MaxBytes = JsonBodyReader.MaxBytes;

    public static async Task<(T? Value, IResult? Failure)> ReadAsync<T>(
        HttpRequest request,
        CancellationToken cancellationToken,
        int maxBytes = MaxBytes,
        bool allowPlainText = false)
        where T : class
    {
        var (value, failure) = await JsonBodyReader.ReadAsync<T>(
            request.ContentType,
            request.ContentLength,
            request.Body,
            cancellationToken,
            maxBytes,
            allowPlainText);
        return (value, Result(failure));
    }

    // The raw body, at most 32 KB (or maxBytes), for an endpoint that also needs the exact bytes (to hash them).
    // Parse reads the same bytes as JSON.
    public static async Task<(ReadOnlyMemory<byte> Body, IResult? Failure)> ReadBytesAsync(
        HttpRequest request,
        CancellationToken cancellationToken,
        int maxBytes = MaxBytes,
        bool allowPlainText = false)
    {
        var (body, failure) = await JsonBodyReader.ReadBytesAsync(
            request.ContentType,
            request.ContentLength,
            request.Body,
            cancellationToken,
            maxBytes,
            allowPlainText);
        return (body, Result(failure));
    }

    public static (T? Value, IResult? Failure) Parse<T>(ReadOnlyMemory<byte> body)
        where T : class
    {
        var (value, failure) = JsonBodyReader.Parse<T>(body);
        return (value, Result(failure));
    }

    // A 400 about a value is a validation problem keyed by its JSON path; the other refusals are a problem with their sentence.
    internal static IResult? Result(BodyProblem? problem) => problem switch
    {
        null => null,
        { Errors: { } errors } => Results.ValidationProblem(errors.ToDictionary(error => error.Key, error => error.Value)),
        _ => Results.Problem(statusCode: problem.Status, detail: problem.Detail),
    };
}
