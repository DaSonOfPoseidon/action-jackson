using System.Diagnostics;
using System.Threading.Channels;
using ActionJackson.Data;

namespace ActionJackson.Api.Platform;

// The hand-off between the request path and a background writer: a bounded channel that drops when full, so a slow or
// dead database can never slow a request down or grow memory. Request metrics and the telemetry beacon both use it.
public class BatchQueue<T>
{
    private readonly Channel<T> channel;
    private long dropped;

    public BatchQueue(int capacity)
    {
        channel = Channel.CreateBounded<T>(
            new BoundedChannelOptions(Math.Max(1, capacity))
            {
                FullMode = BoundedChannelFullMode.DropWrite,

                // The writer's loop and a test's FlushAsync may both read.
                SingleReader = false,
                SingleWriter = false,
            },
            _ => Interlocked.Increment(ref dropped));
    }

    // Rows lost to a full channel since the host started.
    public long Dropped => Interlocked.Read(ref dropped);

    public ChannelReader<T> Reader => channel.Reader;

    // Never blocks. A row that does not fit is dropped and counted.
    public void Enqueue(T item) => channel.Writer.TryWrite(item);

    // Rows dropped since the last call, and zeroes the count.
    internal long TakeDropped() => Interlocked.Exchange(ref dropped, 0);
}

// Writes queued rows in batches, off the request path. A batch that fails is logged and dropped: no retry storm, and
// the host keeps running. A subclass says how a batch is added to the context.
public abstract class BatchWriter<T>(
    BatchQueue<T> queue,
    IServiceScopeFactory scopes,
    TimeSpan flushInterval,
    int batchSize,
    ILogger logger,
    string what) : BackgroundService
{
    // One failed or slow batch is cut off after this long.
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DropReportEvery = TimeSpan.FromMinutes(1);

    private readonly int size = Math.Max(1, batchSize);

    // One flush at a time: the loop's and a caller's of FlushAsync, so a batch the loop has read is written before a
    // flush that follows it returns.
    private readonly SemaphoreSlim flushing = new(1, 1);

    private long lastDropReport = Stopwatch.GetTimestamp();

    // Adds the rows of one batch to the context; the writer saves it.
    protected abstract void Add(CoreDbContext db, List<T> batch);

    // Writes everything queued so far, and returns when it is written (or failed and was logged). Tests use it
    // instead of waiting for the interval.
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await flushing.WaitAsync(cancellationToken);
        try
        {
            await FlushAvailableAsync(cancellationToken);
        }
        finally
        {
            flushing.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(stoppingToken))
            {
                // Let rows pile up for one interval, unless a batch is already waiting.
                if (queue.Reader.Count < size)
                {
                    await Task.Delay(flushInterval, stoppingToken);
                }

                await FlushAsync(stoppingToken);
                ReportDrops();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: StopAsync drains what is left.
        }
    }

    // Stops the loop, then writes what is left, bounded by the host's shutdown timeout.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try
        {
            await FlushAsync(cancellationToken);
            ReportDrops();
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Shutdown ended before the last {What} were written.", what);
        }
    }

    private async Task FlushAvailableAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var batch = new List<T>(Math.Min(size, 64));
            while (batch.Count < size && queue.Reader.TryRead(out var item))
            {
                batch.Add(item);
            }

            if (batch.Count == 0)
            {
                return;
            }

            await WriteAsync(batch, cancellationToken);
        }
    }

    private async Task WriteAsync(List<T> batch, CancellationToken cancellationToken)
    {
        var write = SaveAsync(batch, cancellationToken);
        try
        {
            // WaitAsync enforces the limit even when the driver ignores the token.
            await write.WaitAsync(BatchTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Observe(write);
            throw;
        }
        catch (Exception e)
        {
            Observe(write);
            logger.LogError(e, "Could not write {Count} {What}; they are dropped.", batch.Count, what);
        }
    }

    private async Task SaveAsync(List<T> batch, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BatchTimeout);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        Add(db, batch);
        await db.SaveChangesAsync(timeout.Token);
    }

    // An abandoned write may still fail later: observe that, so it is never an unhandled error.
    private static void Observe(Task write) =>
        _ = write.ContinueWith(
            finished => finished.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    // At most one line a minute, however many rows were dropped.
    private void ReportDrops()
    {
        if (Stopwatch.GetElapsedTime(lastDropReport) < DropReportEvery)
        {
            return;
        }

        var dropped = queue.TakeDropped();
        lastDropReport = Stopwatch.GetTimestamp();
        if (dropped > 0)
        {
            logger.LogWarning("The {What} queue was full: {Dropped} rows were dropped in the last minute.", what, dropped);
        }
    }
}
