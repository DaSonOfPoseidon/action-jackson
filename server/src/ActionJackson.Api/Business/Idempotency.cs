using System.Text;
using ActionJackson.Core;
using ActionJackson.Core.Offline;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Business;

// The optional Idempotency-Key of a write that must not happen twice (a booking retried by the browser, or
// by the edge's offline outbox). The first 201 is stored as a receipt in core.edge_receipts, in the same
// transaction as the write; a retry with the same key and the same request gets that answer back instead of
// a second booking. The key is untrusted input: a UUID or a 400.
internal static class Idempotency
{
    // The receipt's primary key (see the Initial migration of core).
    internal const string ReceiptKeyConstraint = "pk_edge_receipts";

    // The key of the request (IdempotencyKeys.Read has the rules): null with no header, a failure for anything that is not one UUID.
    public static (string? Key, IResult? Failure) ReadKey(HttpRequest request)
    {
        var read = IdempotencyKeys.Read(request.Headers[IdempotencyKeys.Header]);
        return read.Valid
            ? (read.Key, null)
            : (null, Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [IdempotencyKeys.Header] = [IdempotencyKeys.BadKeyMessage],
            }));
    }

    // A replayed request must carry a key: it is what makes sending it again safe. The edge always sends one.
    public static IResult MissingKey() =>
        Results.ValidationProblem(new Dictionary<string, string[]>
        {
            [IdempotencyKeys.Header] = [IdempotencyKeys.MissingKeyMessage],
        });

    // Held until the transaction ends: two requests with one idempotency key take turns, whatever their email or endpoint. In the
    // order of every writer that takes it: the email's lock first, then this one, then the day's.
    public static Task LockKeyAsync(BusinessDbContext db, Site site, string key, CancellationToken cancellationToken)
    {
        var lockKey = $"{site.Schema()}:key:{key}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
    }

    public static Task<EdgeReceipt?> FindAsync(CoreDbContext core, string key, CancellationToken cancellationToken) =>
        core.EdgeReceipts.AsNoTracking().SingleOrDefaultAsync(receipt => receipt.IdempotencyKey == key, cancellationToken);

    // The receipt of a request that carried this key: the stored answer when it was made by this site, for
    // this endpoint and this body, and a 422 when the key was used for anything else.
    public static IResult Answer(EdgeReceipt receipt, Site site, string endpoint, string hash, HttpResponse response)
    {
        if (receipt.Site != site
            || !string.Equals(receipt.Endpoint, endpoint, StringComparison.Ordinal)
            || !string.Equals(receipt.RequestHash, hash, StringComparison.Ordinal))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                detail: IdempotencyKeys.DifferentRequestMessage);
        }

        response.Headers[IdempotencyKeys.ReplayedHeader] = "true";
        return Results.Text(receipt.ResponseBody, "application/json", Encoding.UTF8, receipt.ResponseStatus);
    }

    // A request that lost the race to insert its receipt: its transaction has been rolled back, and the
    // winner's receipt is in the table.
    public static bool IsReceiptKeyViolation(Exception error) => UniqueNumber.IsUniqueViolation(error, ReceiptKeyConstraint);
}
