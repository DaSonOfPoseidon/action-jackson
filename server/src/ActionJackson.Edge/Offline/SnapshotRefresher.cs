using System.Threading.Channels;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Platform;

namespace ActionJackson.Edge.Offline;

// What one fetch of the snapshot came to.
internal enum RefreshResult
{
    // A newer snapshot replaced the one held.
    Taken,

    // A good snapshot that is not newer than the one held (the API's clock decides, not the order of arrival).
    Kept,

    // Anything else: the API did not answer, did not answer 200 application/json, answered too much, or answered text that is not
    // exactly the contract. The snapshot held stays.
    Failed,
}

// Fetches GET {ApiUrl}/internal/edge/snapshot with the edge's key, now and then every Edge:SnapshotInterval, and soon after a write
// the proxy forwarded (RequestRefresh). Every failure is logged (a status or an exception type, never a body or the key) and the last
// good snapshot stays: a broken refresher never takes the edge down.
internal sealed class SnapshotRefresher : IDisposable
{
    // A fetch gives up after this long, the proxy's own total: the whole of it, the answer's body included (HttpClient.Timeout ends with
    // the headers when the body is streamed, so an API that sends headers and then trickles would hold the loop forever).
    internal TimeSpan FetchTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private readonly EdgeSettings settings;
    private readonly SnapshotStore store;
    private readonly TimeProvider clock;
    private readonly ILogger<SnapshotRefresher> logger;
    private readonly HttpClient client;

    // One fetch in flight (the loop) and at most one asked for meanwhile: a burst of writes is one more fetch, not one each.
    private readonly Channel<bool> requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public SnapshotRefresher(EdgeSettings settings, SnapshotStore store, TimeProvider clock, ILogger<SnapshotRefresher> logger)
    {
        this.settings = settings;
        this.store = store;
        this.clock = clock;
        this.logger = logger;
        client = BackgroundHttp.Create(settings, Timeout.InfiniteTimeSpan);
    }

    // Asks for a fetch soon. Never blocks and never throws.
    public void RequestRefresh() => requests.Writer.TryWrite(true);

    // The loop, run by OfflineWorker until the edge stops.
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(stoppingToken);
                await WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // RefreshAsync catches what a fetch can throw; this keeps the loop alive whatever else does.
                logger.LogError("The snapshot refresher failed ({Exception}).", e.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    // One fetch. Public so a test can drive it.
    public async Task<RefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(FetchTimeout);
            var token = deadline.Token;
            using var request = new HttpRequestMessage(HttpMethod.Get, settings.ApiUrl + "/internal/edge/snapshot");
            request.Headers.TryAddWithoutValidation(EdgeHeaders.Key, settings.Key);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode != StatusCodes.Status200OK)
            {
                logger.LogWarning("The snapshot was not fetched: the API answered {Status}.", (int)response.StatusCode);
                return RefreshResult.Failed;
            }

            if (response.Content.Headers.ContentType?.MediaType?.Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
            {
                logger.LogWarning("The snapshot was not fetched: the API's answer is not application/json.");
                return RefreshResult.Failed;
            }

            var json = await ReadCappedAsync(response, token);
            if (json is null)
            {
                logger.LogWarning("The snapshot was not taken: the API's answer is over {Limit} bytes.", settings.SnapshotMaxBytes);
                return RefreshResult.Failed;
            }

            var snapshot = EdgeSnapshot.Read(json);
            switch (store.Offer(snapshot, json))
            {
                case OfferResult.NotNewer:
                    return RefreshResult.Kept;
                case OfferResult.FromTheFuture:
                    logger.LogWarning("The snapshot was refused: it is from the future by the edge's clock (the API's clock is ahead).");
                    return RefreshResult.Failed;
            }

            logger.LogInformation("The snapshot as of {AsOf:O} was taken.", snapshot.AsOf);
            return RefreshResult.Taken;
        }
        catch (EdgeSnapshotException)
        {
            logger.LogWarning("The snapshot was refused: it is not what the contract says.");
            return RefreshResult.Failed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // A refused connection, a timeout, a cut stream, text that is not UTF-8. Only the type: its message can name an address.
            logger.LogWarning("The snapshot was not fetched ({Exception}).", e.GetType().Name);
            return RefreshResult.Failed;
        }
    }

    public void Dispose() => client.Dispose();

    // The answer's text, or null when it is over the limit (a declared length, or the bytes counted as they arrive).
    private async Task<string?> ReadCappedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var limit = settings.SnapshotMaxBytes;
        if (response.Content.Headers.ContentLength > limit)
        {
            return null;
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        // Strict UTF-8: bytes that are not text are a failed fetch, never a snapshot with replacement characters.
        return new System.Text.UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // The next interval, or a request for a fetch, whichever comes first. The request is only read here, so one that arrives while a
    // fetch is running is still there afterwards.
    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tick = Task.Delay(settings.SnapshotInterval, clock, linked.Token);
        var asked = requests.Reader.WaitToReadAsync(linked.Token).AsTask();
        await Task.WhenAny(tick, asked);
        await linked.CancelAsync();
        requests.Reader.TryRead(out _);
        foreach (var task in new[] { tick, asked })
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
                // The one that lost.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}
