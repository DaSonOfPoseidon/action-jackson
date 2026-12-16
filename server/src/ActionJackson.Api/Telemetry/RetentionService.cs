using ActionJackson.Core;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Telemetry;

// What one retention run did: the rows deleted from each table (by step name), and the steps that failed.
public sealed record RetentionResult(IReadOnlyDictionary<string, long> Deleted, int Failures);

// Deletes what the tables must not keep for ever. Once shortly after the API starts (RetentionStartDelay; after the
// migrations, since hosted services start when the app runs) and then every 24 hours:
//   page_views, web_vitals, request_metrics   older than Telemetry:RetentionDays (default 183, six months)
//   client_errors, server_errors              not seen for Telemetry:RetentionDays
//   email_outbox                              Sent, and sent more than Telemetry:SentEmailDays ago (default 30)
//   offline_refusals (lan.*, car.*)           received more than Telemetry:RetentionDays ago: what a customer sent that the API refused
//                                             after the edge queued it, kept for an admin to answer (index on received_at)
// Never the audit log, and never a Pending or Failed email: those are the only record that a message still has to go,
// or never did. Never an edge_receipt either: the edge sends a request again for as long as it has no recorded answer, and this
// run starts 30 seconds after the API does, so after a long outage a receipt deleted just before the resend that needs it would
// make a second consultation or booking. A receipt holds no personal data of its own (a key, a hash, the number or the booked
// times) and belongs to a request or booking row that is kept anyway, so they do not grow on their own. (ix_edge_receipts_created_at,
// made for this step, is not used now and stays.) A boundary row is kept ("older than", not "as old as"). Deletes run in batches, so no statement is big.
// A failure is logged and the step is tried again at the next run; it never stops the API.
public sealed class RetentionService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<TelemetryOptions> options,
    ILogger<RetentionService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    // One delete statement is cut off after this long, whatever the driver does with its token.
    private static readonly TimeSpan StatementTimeout = TimeSpan.FromMinutes(2);

    private readonly TaskCompletionSource firstRun = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Completes when the run at startup has finished, whatever its outcome. Tests wait on it.
    public Task FirstRun => firstRun.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(options.Value.RetentionStartDelay, clock, stoppingToken);
            while (true)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(e, "Retention could not run; it is tried again in {Hours} hours.", Interval.TotalHours);
                }

                firstRun.TrySetResult();
                await Task.Delay(Interval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    // One run: every step, each in batches. A step that fails is logged and counted, and the others still run.
    public async Task<RetentionResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var telemetryCutoff = now - TimeSpan.FromDays(settings.RetentionDays);
        var emailCutoff = now - TimeSpan.FromDays(settings.SentEmailDays);

        var steps = new List<Step>();
        foreach (var site in Enum.GetValues<Site>())
        {
            // One statement per site, so each can use the index on (site, at).
            steps.Add(new Step($"page_views({site.Schema()})", "page_views", "site = {1} AND at < {0}", telemetryCutoff, site.Schema()));
            steps.Add(new Step($"web_vitals({site.Schema()})", "web_vitals", "site = {1} AND at < {0}", telemetryCutoff, site.Schema()));
        }

        steps.Add(new Step("request_metrics", "request_metrics", "at < {0}", telemetryCutoff, null));
        steps.Add(new Step("client_errors", "client_errors", "last_seen < {0}", telemetryCutoff, null));
        steps.Add(new Step("server_errors", "server_errors", "last_seen < {0}", telemetryCutoff, null));

        // A Sent row only, by the time it was sent: a Pending or Failed one is never in the condition.
        steps.Add(new Step("email_outbox", "email_outbox", "status = 'Sent' AND sent_at < {0}", emailCutoff, null));

        // The refused offline replays of each business site, in that site's own schema, by when the edge received them.
        foreach (var site in BusinessSites.All)
        {
            steps.Add(new Step($"offline_refusals({site.Schema()})", "offline_refusals", "received_at < {0}", telemetryCutoff, null, site.Schema()));
        }

        var deleted = new Dictionary<string, long>(StringComparer.Ordinal);
        var failures = 0;
        foreach (var step in steps)
        {
            try
            {
                deleted[step.Name] = await DeleteAllAsync(step, settings.DeleteBatchSize, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures++;
                logger.LogError(e, "Retention could not delete from {Step}; it is tried again at the next run.", step.Name);
            }
        }

        var summary = string.Join(", ", deleted.Where(pair => pair.Value > 0).Select(pair => $"{pair.Key}={pair.Value}"));
        if (summary.Length > 0)
        {
            logger.LogInformation("Retention deleted {Summary}.", summary);
        }

        return new RetentionResult(deleted, failures);
    }

    private async Task<long> DeleteAllAsync(Step step, int batchSize, CancellationToken cancellationToken)
    {
        // The schema, table and condition are constants of this file, never input; the cutoff and the site are parameters.
        var sql = $"DELETE FROM {step.Schema}.{step.Table} WHERE ctid = ANY (ARRAY(SELECT ctid FROM {step.Schema}.{step.Table} WHERE {step.Where} LIMIT {batchSize}))";
        object[] arguments = step.Site is null ? [step.Cutoff.UtcDateTime] : [step.Cutoff.UtcDateTime, step.Site];

        long total = 0;
        int deleted;
        do
        {
            deleted = await DeleteBatchAsync(sql, arguments, cancellationToken);
            total += deleted;
        }
        while (deleted >= batchSize);

        return total;
    }

    private async Task<int> DeleteBatchAsync(string sql, object[] arguments, CancellationToken cancellationToken)
    {
        var delete = RunStatementAsync(sql, arguments, cancellationToken);
        try
        {
            // WaitAsync enforces the limit even when the driver ignores the token (a pitfall of this repo).
            return await delete.WaitAsync(StatementTimeout, cancellationToken);
        }
        catch (Exception)
        {
            // An abandoned statement may still fail later: observe that, so it is never unhandled.
            _ = delete.ContinueWith(
                finished => finished.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    // A scope and context of its own, so an abandoned statement never holds the caller's.
    private async Task<int> RunStatementAsync(string sql, object[] arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StatementTimeout);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        return await db.Database.ExecuteSqlRawAsync(sql, arguments, timeout.Token);
    }

    private sealed record Step(string Name, string Table, string Where, DateTimeOffset Cutoff, string? Site, string Schema = "core");
}
