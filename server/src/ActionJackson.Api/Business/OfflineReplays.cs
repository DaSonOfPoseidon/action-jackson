using System.Text;
using System.Text.Json;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Offline;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ActionJackson.Api.Business;

// The two public writes the edge queues while the API is down (a consultation request and a booking), sent again once it is back with
// X-Edge-Replay (EdgeTrustMiddleware has decided whether a request is such a replay: only one with the edge's key and a well-formed
// received time is). A replay is answered as the same request would be, and when that answer is a 4xx the refusal is kept in the site's
// offline_refusals table, in the same request, so that nothing a customer sent is dropped without anyone seeing it. The row is written
// for a trusted replay only, never for an ordinary request, and a request that failed before the middleware knew it was a replay
// cannot be one. A 2xx is the work done and a 5xx is the edge's to retry, so neither is kept. If the row cannot be written the
// answer is a 500: the edge keeps the request and sends it again. Once the row is saved, the answer carries X-Refusal-Kept
// (RefusalKept): it tells the edge a 4xx was kept, so that it may delete the queued request; a 4xx without it was not.
internal sealed class OfflineReplays(IServiceProvider services, TimeProvider clock)
{
    // The columns of the list are cut to these. The body is never cut: it is at most what the endpoints read (32 KB).
    internal const int MaxName = 200;
    internal const int MaxEmail = 320;
    internal const int MaxPhone = 50;

    private const string KeyIndex = "ix_offline_refusals_idempotency_key";

    // Reads the Idempotency-Key and the body of a public write, hands them to `handle` and returns its answer. Without a replay this is
    // exactly what the endpoint did itself: a bad key is refused before the body is read, then the body's own refusals, then the work.
    // `keyRequired` makes a replay without a key a 400 (a booking: a retry without one could book twice).
    public async Task<IResult> RunAsync(
        Site site,
        string kind,
        HttpContext http,
        bool keyRequired,
        Func<string?, ReadOnlyMemory<byte>, CancellationToken, Task<IResult>> handle,
        CancellationToken cancellationToken)
    {
        var receivedAt = http.GetReplayReceivedAt();
        var (key, keyFailure) = Idempotency.ReadKey(http.Request);
        if (keyFailure is not null && receivedAt is null)
        {
            return keyFailure;
        }

        // A replay's body is read even when its key is bad, so that the refusal keeps what the customer sent.
        var (body, bodyFailure) = await JsonBody.ReadBytesAsync(http.Request, cancellationToken);
        var result = keyFailure
            ?? bodyFailure
            ?? (receivedAt is not null && key is null && keyRequired
                ? Idempotency.MissingKey()
                : await handle(key, body, cancellationToken));

        if (receivedAt is { } received && Describe(result) is { } refusal)
        {
            // The body is only known when it was read: a refusal of the body itself (too large, not JSON content) has none.
            ReadOnlyMemory<byte>? kept = bodyFailure is null ? (ReadOnlyMemory<byte>?)body : null;
            await RecordAsync(site, kind, key, received, kept, refusal, cancellationToken);

            // Only now that the row is saved (or this key's row was already there): the edge deletes the queued request on this header,
            // so it is set on nothing else, and a failed save throws before it.
            http.Response.Headers[RefusalKept.Header] = RefusalKept.Value;
        }

        return result;
    }

    // What the 4xx answer says, for the row. Null for any answer that is not a 4xx.
    internal static Refusal? Describe(IResult result)
    {
        if (result is not IStatusCodeHttpResult { StatusCode: { } status and >= 400 and < 500 })
        {
            return null;
        }

        var problem = (result as IValueHttpResult)?.Value as ProblemDetails;
        var errors = problem is HttpValidationProblemDetails validation ? validation.Errors : null;
        return new Refusal(
            status,
            problem?.Title ?? ReasonPhrases.GetReasonPhrase(status) ?? "Refused",
            problem?.Detail,
            JsonSerializer.Serialize(errors ?? new Dictionary<string, string[]>()));
    }

    private async Task RecordAsync(
        Site site,
        string kind,
        string? key,
        DateTimeOffset receivedAt,
        ReadOnlyMemory<byte>? body,
        Refusal refusal,
        CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        var (name, email, phone) = body is { } read ? Contact(read.Span) : (null, null, null);

        for (var attempt = 0; ; attempt++)
        {
            // Entities from the request's own work must not leak in.
            db.ChangeTracker.Clear();
            db.OfflineRefusals.Add(new OfflineRefusal
            {
                Kind = kind,
                ReceivedAt = receivedAt,
                RefusedAt = clock.GetUtcNow(),
                Status = refusal.Status,
                Title = refusal.Title,
                Detail = refusal.Detail,
                Errors = refusal.Errors,
                Name = name,
                Email = email,
                Phone = phone,
                Body = body is { } text ? BodyJson(text.Span, asString: attempt > 0) : null,
                IdempotencyKey = key,
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException e) when (key is not null && UniqueNumber.IsUniqueViolation(e, KeyIndex))
            {
                // This key's refusal is already kept (the same request refused again): one row, not two.
                db.ChangeTracker.Clear();
                return;
            }
            catch (DbUpdateException e) when (attempt == 0 && body is not null && IsDataException(e))
            {
                // The body is valid JSON text that jsonb will not hold (a NUL or a lone surrogate in a string): keep it as one string.
            }
        }
    }

    // The request as received: JSON text as it is, and a body that is not JSON (or that jsonb refused) as one JSON string of its text, so
    // it is never lost and never interpreted. NUL cannot be in a jsonb string, so it is replaced.
    internal static string BodyJson(ReadOnlySpan<byte> body, bool asString)
    {
        var text = Encoding.UTF8.GetString(body);
        if (!asString && IsJson(body))
        {
            return text.TrimStart('\uFEFF');
        }

        return JsonSerializer.Serialize(text.Replace('\0', '\uFFFD'));
    }

    private static bool IsJson(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Postgres class 22: a value the column cannot hold (22P05 for a NUL or an unsupported escape, 22P02, 22021).
    private static bool IsDataException(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: { } state } && state.StartsWith("22", StringComparison.Ordinal);

    // The name, email and phone the body gave, for the list (customer.* for a consultation, the body's own for a booking). Whatever the
    // body is, this never throws: a value that is not text, or not readable text, is nothing.
    internal static (string? Name, string? Email, string? Phone) Contact(ReadOnlySpan<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, null);
            }

            var owner = Member(root, "customer") is { ValueKind: JsonValueKind.Object } customer ? customer : root;
            return (Text(owner, "name", MaxName), Text(owner, "email", MaxEmail), Text(owner, "phone", MaxPhone));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A property name or value that is not readable text (a lone surrogate escape) throws InvalidOperationException.
            return (null, null, null);
        }
    }

    // The member by name, ignoring case as the endpoints' own reading does.
    private static JsonElement? Member(JsonElement owner, string name)
    {
        foreach (var property in owner.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static string? Text(JsonElement owner, string name, int max)
    {
        if (Member(owner, name) is not { ValueKind: JsonValueKind.String } value)
        {
            return null;
        }

        string? text;
        try
        {
            text = value.GetString();
        }
        catch (InvalidOperationException)
        {
            // A string with a lone surrogate escape cannot be read as text.
            return null;
        }

        if (text is null)
        {
            return null;
        }

        var clean = new string([.. text.Where(c => !char.IsControl(c))]).Trim();
        if (clean.Length > max)
        {
            var length = char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max;
            clean = clean[..length];
        }

        return clean.Length == 0 ? null : clean;
    }

    internal sealed record Refusal(int Status, string Title, string? Detail, string Errors);
}
