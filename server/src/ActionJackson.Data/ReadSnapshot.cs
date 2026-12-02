using System.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data;

// Runs several reads against one snapshot of the database. A detail page is built from a few queries (the row, its lines, its
// payments, their sum), and under the default isolation each sees the rows as they are when it runs, so a commit between two of
// them gives a page that never existed (a Paid invoice with a balance, a ledger that does not add up to the paid amount).
// A repeatable-read transaction in Postgres is one snapshot, taken at its first query. It only reads, so it cannot conflict
// with a writer and needs no retry. A context already in a transaction of the caller's reads in that one.
public static class ReadSnapshot
{
    public static async Task<T> ExecuteAsync<T>(
        BusinessDbContext db,
        Func<CancellationToken, Task<T>> read,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(read);

        if (db.Database.CurrentTransaction is not null)
        {
            return await read(cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            var result = await read(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            // Not the caller's token: a cancelled request must still end the transaction.
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
