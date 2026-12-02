using ActionJackson.Api.Email;
using ActionJackson.Core;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Admin;

// The email outbox's depth: what waits to be sent, what gave up, and when the longest waiting one was queued.
public sealed record OutboxStatus(int Pending, int Failed, DateTimeOffset? OldestPendingAt);

// `Db` is "ok" or "down". The outbox is null when the database did not answer. An answering API is the PC's own status, so
// this carries nothing for it; the edge answers its own /healthz and never calls the API.
public sealed record HostStatus(string Db, OutboxStatus? Outbox, bool SmtpConfigured, DateTimeOffset ServerTime);

// The admin's read of how the host is: whether the database answers, how many emails wait or failed, and whether SMTP is set.
// Read-only and never writes. The three outbox figures are read in one snapshot, so they are of one moment.
public sealed class HostStatusAdmin(CoreDbContext core, IOptions<SmtpOptions> smtp, TimeProvider clock)
{
    public async Task<IResult> StatusAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(await ReadAsync(cancellationToken));
    }

    public async Task<HostStatus> ReadAsync(CancellationToken cancellationToken)
    {
        var smtpConfigured = smtp.Value.Enabled;
        try
        {
            var outbox = await ReadSnapshot.ExecuteAsync(
                core,
                async token => new OutboxStatus(
                    await core.EmailOutbox.AsNoTracking().CountAsync(row => row.Status == EmailStatus.Pending, token),
                    await core.EmailOutbox.AsNoTracking().CountAsync(row => row.Status == EmailStatus.Failed, token),
                    await core.EmailOutbox.AsNoTracking()
                        .Where(row => row.Status == EmailStatus.Pending)
                        .MinAsync(row => (DateTimeOffset?)row.CreatedAt, token)),
                cancellationToken);
            return new HostStatus("ok", outbox, smtpConfigured, clock.GetUtcNow());
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A refused connection, a timeout, a query that fails: the database is down for our purposes. A client that
            // left is not: its cancellation is let through.
            return new HostStatus("down", null, smtpConfigured, clock.GetUtcNow());
        }
    }
}
