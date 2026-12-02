using ActionJackson.Api.Business;
using ActionJackson.Data;

namespace ActionJackson.Api.Admin;

// Thrown from inside a write's transaction to roll it back and answer with the refusal.
internal sealed class AdminRefusedException(IResult result) : Exception("The admin change was refused.")
{
    public IResult Result { get; } = result;
}

// What the admin's money endpoints (quotes, invoices) share for a write.
internal static class AdminWrite
{
    // Runs a write as one transaction across the site's schema and core. A refusal the work returns, or throws as an
    // AdminRefusedException (which rolls everything back), is answered as is; the database ending a deadlock is
    // decided again, now that the other write has committed.
    public static async Task<IResult?> RunAsync(
        BusinessDbContext db,
        CoreDbContext core,
        Func<CancellationToken, Task<IResult?>> work,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await BusinessTransaction.ExecuteAsync(
                    db,
                    core,
                    async token =>
                    {
                        // Entities from an earlier attempt must not leak in: the contexts are scoped to the request.
                        db.ChangeTracker.Clear();
                        core.ChangeTracker.Clear();
                        return await work(token);
                    },
                    cancellationToken);
            }
            catch (AdminRefusedException refused)
            {
                return refused.Result;
            }
            catch (Exception e) when (attempt < BookingData.MaxAttempts && BookingData.IsDeadlock(e))
            {
                // Decide it again.
            }
        }
    }

    // A clock that has not moved past the last write is stepped one microsecond on, so the version always changes.
    public static DateTimeOffset Stepped(DateTimeOffset now, DateTimeOffset updatedAt) =>
        now <= updatedAt ? updatedAt.AddTicks(10) : now;
}
