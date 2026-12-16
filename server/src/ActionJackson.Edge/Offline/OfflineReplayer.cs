using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using ActionJackson.Core;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Platform;
using ActionJackson.Edge.Proxy;
using Microsoft.Data.Sqlite;

namespace ActionJackson.Edge.Offline;

// What one pass of the replay did.
internal enum ReplayPass
{
    // Nothing was due.
    Idle,

    // It went through every due request.
    Finished,

    // It stopped early: the API is down (no connection, or a probe that fails after a request failed).
    Stopped,
}

// Sends the requests the edge took in while the PC was down (QueueStore) to the API, in order, once it is back. The promise: a request
// leaves the queue only when the API has booked it (a 201) or kept its refusal (a 4xx with X-Refusal-Kept), never for any other answer,
// a timeout or a crash. The API makes each send safe to repeat (the Idempotency-Key's receipt), so a send whose answer was lost, or an
// edge killed between the 201 and the update of its row, sends again and gets the same receipt, never a second booking.
//
// A pass sends the due requests one at a time, oldest first: POST to the API with the stored bytes and the headers of a replay (the key, the
// original client address and user agent, and X-Edge-Replay, the instant the edge received it). Then:
//   201                       done (a booking's `status`, Scheduled or NeedsReview; unreadable counts as Scheduled);
//   a 4xx with X-Refusal-Kept refused (the API saved it in its offline_refusals list for the admin);
//   no connection             the API is down: MarkDown, stop the pass, and it was not an attempt;
//   anything else             the request stays (any other 4xx, a 5xx, a timeout, another 2xx or a 3xx). The API is probed: if it is down the
//                             pass stops and it was not an attempt (a failure true of every request is never charged to one, docs/pitfalls.md);
//                             if it is up, it counts an attempt, waits 1, 2, 4, ... up to 60 minutes, and the pass goes on with the next.
// There is no limit of attempts: a request is never given up. From the fifth attempt each failure is an Error in the log (the row's id, site,
// kind and status only: never the body, email, address or key).
//
// What is cleared of a visitor, and when, is QueueStore's. After a pass that sent something the snapshot is asked for again.
internal sealed class OfflineReplayer : IDisposable
{
    // From this attempt on a failure is logged as an Error.
    internal const int ErrorFromAttempt = 5;

    // The answer's body is read for a 201 only, and no more than this: it is `{"reference","kind","startsAt","endsAt","status"}`.
    private const int MaxAnswerBytes = 16 * 1024;

    private readonly EdgeSettings settings;
    private readonly QueueStore queue;
    private readonly ApiHealth health;
    private readonly SnapshotRefresher refresher;
    private readonly SnapshotStore snapshots;
    private readonly TimeProvider clock;
    private readonly ILogger<OfflineReplayer> logger;
    private readonly HttpClient client;

    // A wake-up for the loop: one waiting is enough (the API came back).
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public OfflineReplayer(
        EdgeSettings settings,
        QueueStore queue,
        ApiHealth health,
        SnapshotRefresher refresher,
        SnapshotStore snapshots,
        TimeProvider clock,
        ILogger<OfflineReplayer> logger)
    {
        this.settings = settings;
        this.queue = queue;
        this.health = health;
        this.refresher = refresher;
        this.snapshots = snapshots;
        this.clock = clock;
        this.logger = logger;
        client = BackgroundHttp.Create(settings, Timeout.InfiniteTimeSpan);
        health.CameUp += Wake;
    }

    // Asks for a pass soon. Never blocks and never throws.
    public void Wake() => wake.Writer.TryWrite(true);

    // The loop, run by OfflineWorker until the edge stops: a pass when the breaker turns Up, and every Edge:HealthInterval while something is
    // due (and at start: the edge may have been restarted with requests waiting). It never ends with an exception.
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                DeleteOld();
                if (!health.IsDown && queue.AnyDue(clock.GetUtcNow()))
                {
                    await RunPassAsync(stoppingToken);
                }

                await WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // A pass catches what a send can throw; this keeps the loop alive whatever else does (a database that failed, a bug).
                logger.LogError("The replay of the queue failed ({Exception}).", e.GetType().Name);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    // Clears and deletes what was answered more than 48 hours ago (QueueStore.DeleteOld has the rule). The snapshot that is on disk, usable or
    // not, is what tells whether the API's bookings are in it for good: a booked time stays held until one made 5 minutes after its answer is
    // on disk (one only in memory is gone at a restart, which loads the older one).
    public void DeleteOld() => queue.DeleteOld(clock.GetUtcNow(), snapshots.PersistedAsOf);

    // One pass over the requests that are due. Public so a test can drive it.
    public async Task<ReplayPass> RunPassAsync(CancellationToken cancellationToken)
    {
        long after = 0;
        var sent = false;
        var any = false;
        var result = ReplayPass.Finished;
        while (queue.NextDue(clock.GetUtcNow(), after) is { } row)
        {
            any = true;
            after = row.Id;
            var outcome = await SendAsync(row, cancellationToken);
            if (outcome.Kind == SendKind.NoConnection)
            {
                health.MarkDown();
                result = ReplayPass.Stopped;
                break;
            }

            if (outcome.Kind == SendKind.Answered)
            {
                sent = true;
                continue;
            }

            // The request stays. If the API is not answering at all this is not the request's failure.
            if (!await health.ProbeAsync(cancellationToken))
            {
                result = ReplayPass.Stopped;
                break;
            }

            int attempts;
            try
            {
                attempts = queue.Failed(row.Id, clock.GetUtcNow());
            }
            catch (SqliteException e)
            {
                // The database refuses the update: the row stays as it is and is tried again on the next pass. Going on would only send
                // the next requests with no way to record what the API answers.
                logger.LogError("The attempt at queued request {Id} could not be recorded ({Exception}).", row.Id, e.GetType().Name);
                result = ReplayPass.Stopped;
                break;
            }

            if (attempts >= ErrorFromAttempt)
            {
                logger.LogError(
                    "Queued request {Id} ({Site} {Kind}) still is not taken by the API: attempt {Attempts}, {Failure}.",
                    row.Id,
                    row.Site.Schema(),
                    row.Kind,
                    attempts,
                    outcome.Failure);
            }
        }

        if (sent)
        {
            // The API's data changed: a booking, or a refusal that holds nothing. The snapshot catches up with it.
            refresher.RequestRefresh();
        }

        return !any ? ReplayPass.Idle : result;
    }

    public void Dispose()
    {
        health.CameUp -= Wake;
        client.Dispose();
    }

    private enum SendKind
    {
        Answered,
        NoConnection,
        Stays,
    }

    private readonly record struct Outcome(SendKind Kind, string Failure = "");

    // Sends one request and, when the API gave it its answer (booked or kept), records it. Anything else leaves the row as it was.
    private async Task<Outcome> SendAsync(QueuedRow row, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Build(row);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(settings.ApiActivityTimeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;

            if (response.StatusCode == HttpStatusCode.Created)
            {
                var appointmentStatus = row.Kind == QueuedKind.Booking ? await ReadStatusAsync(response, deadline.Token) : null;
                Record(row, QueueState.Done, status, appointmentStatus);
                return new Outcome(SendKind.Answered);
            }

            if (status is >= 400 and < 500 && KeptRefusal(response))
            {
                Record(row, QueueState.Refused, status, null);
                return new Outcome(SendKind.Answered);
            }

            return new Outcome(SendKind.Stays, $"the API answered {status}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SqliteException e)
        {
            // The API's answer could not be written down. The row stays pending and is sent again (the receipt makes that safe).
            logger.LogError("The answer to queued request {Id} could not be recorded ({Exception}).", row.Id, e.GetType().Name);
            return new Outcome(SendKind.Stays, "the answer could not be recorded");
        }
        catch (Exception e) when (e is HttpRequestException && ApiProxy.CouldNotConnect(e))
        {
            return new Outcome(SendKind.NoConnection);
        }
        catch (Exception e)
        {
            // A timeout, a reset, a cut stream, a header the request refuses: only the type is logged, never its text (it can name an address).
            return new Outcome(SendKind.Stays, e.GetType().Name);
        }
    }

    private void Record(QueuedRow row, QueueState state, int status, string? appointmentStatus)
    {
        queue.Answer(row.Id, state, clock.GetUtcNow(), status, appointmentStatus);
        logger.LogInformation(
            "Queued request {Id} ({Site} {Kind}) was {Result} by the API ({Status}).",
            row.Id,
            row.Site.Schema(),
            row.Kind,
            state == QueueState.Done ? "taken" : "refused and kept",
            status);
    }

    // The request as the API's replay endpoints expect it: the stored bytes as JSON, the edge's key, the original client address and user
    // agent, the key and the instant the edge received it.
    private HttpRequestMessage Build(QueuedRow row)
    {
        var path = row.Kind == QueuedKind.Consultation ? "consultations" : "appointments";
        var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiUrl}/api/{row.Site.Schema()}/{path}")
        {
            Content = new ByteArrayContent(row.Body),
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        request.Headers.TryAddWithoutValidation(EdgeHeaders.Key, settings.Key);
        request.Headers.TryAddWithoutValidation(EdgeHeaders.ClientIp, row.ClientIp);
        request.Headers.TryAddWithoutValidation(EdgeHeaders.Replay, QueueStore.Stamp(row.ReceivedAt));
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.Header, row.Key);
        if (row.UserAgent.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", row.UserAgent);
        }

        return request;
    }

    // Exactly one X-Refusal-Kept, and it is "true": the API saved the refusal in its list. Any other header, or none, is not it.
    private static bool KeptRefusal(HttpResponseMessage response) =>
        response.Headers.TryGetValues(RefusalKept.Header, out var values)
        && values.ToArray() is [var only]
        && only == RefusalKept.Value;

    // A booking's 201 says `status`: Scheduled (it holds its time) or NeedsReview (the time was refused, so it holds none). A body that is
    // not readable (too large, not JSON, no such member, a lone surrogate) counts as Scheduled: holding a time too long is the safe way to
    // be wrong. Both exceptions of a hand read are caught (docs/pitfalls.md).
    private static async Task<string> ReadStatusAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[MaxAnswerBytes + 1];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
            }

            if (length > MaxAnswerBytes)
            {
                return "Scheduled";
            }

            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            return document.RootElement is { ValueKind: JsonValueKind.Object } root
                && root.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String
                && status.GetString() == "NeedsReview"
                    ? "NeedsReview"
                    : "Scheduled";
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or HttpRequestException or IOException or OperationCanceledException)
        {
            // The 201 was the API's answer, whatever happens to the rest of its body (a stall until the deadline included).
            return "Scheduled";
        }
    }

    // The next interval, or a wake-up, whichever comes first. A wake-up that arrives during a pass is still there afterwards.
    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tick = Task.Delay(settings.HealthInterval, clock, linked.Token);
        var asked = wake.Reader.WaitToReadAsync(linked.Token).AsTask();
        await Task.WhenAny(tick, asked);
        await linked.CancelAsync();
        wake.Reader.TryRead(out _);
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
