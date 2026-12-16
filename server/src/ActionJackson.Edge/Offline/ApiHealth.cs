using System.Text.Json;
using ActionJackson.Edge.Platform;

namespace ActionJackson.Edge.Offline;

// The breaker: is the PC's API answering for real? It probes GET {ApiUrl}/healthz every Edge:HealthInterval and is Up only on a 200
// whose JSON has "db":"ok". Everything else is Down: a refused or timed-out connection (3 seconds), any other status (the API's own
// 503 {"db":"down"} included) and text that is not that JSON. A readiness probe that a start-up phase also answers would pass too
// early (docs/pitfalls.md), so a 200 alone proves nothing.
//
// The edge starts as Up: until the first probe says otherwise, a fresh edge with a working API never answers offline. A forward that
// cannot connect marks Down at once (the proxy calls MarkDown), and one good probe marks Up again and asks for a fresh snapshot (the
// data changed while nobody was reading it).
internal sealed class ApiHealth : IDisposable
{
    private const int MaxProbeBytes = 4096;

    private readonly EdgeSettings settings;
    private readonly SnapshotRefresher refresher;
    private readonly TimeProvider clock;
    private readonly ILogger<ApiHealth> logger;
    private readonly HttpClient client;
    private volatile bool down;

    public ApiHealth(EdgeSettings settings, SnapshotRefresher refresher, TimeProvider clock, ILogger<ApiHealth> logger)
    {
        this.settings = settings;
        this.refresher = refresher;
        this.clock = clock;
        this.logger = logger;
        client = BackgroundHttp.Create(settings, Timeout.InfiniteTimeSpan);
    }

    // A probe gives up after this long, the whole of it (the headers and the body), whatever HttpClient does with its own timeout.
    internal TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(3);

    public bool IsDown => down;

    // Raised when a probe finds the API Up after it was Down: the replay of the queue starts on it, without waiting for its own interval.
    public event Action? CameUp;

    // A forward could not reach the API. Down until a probe says otherwise.
    public void MarkDown()
    {
        if (!down)
        {
            down = true;
            logger.LogWarning("The API is marked down: a request could not reach it.");
        }
    }

    // The loop, run by OfflineWorker until the edge stops.
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(settings.HealthInterval, clock);
        do
        {
            try
            {
                await ProbeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError("The health probe failed ({Exception}).", e.GetType().Name);
            }
        }
        while (await WaitForNextAsync(timer, stoppingToken));
    }

    // One probe. Returns whether the API is Up now. Public so a test can drive it.
    public async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        var healthy = await IsHealthyAsync(cancellationToken);
        if (healthy && down)
        {
            down = false;
            logger.LogInformation("The API is up again.");
            refresher.RequestRefresh();
            CameUp?.Invoke();
        }
        else if (!healthy && !down)
        {
            down = true;
            logger.LogWarning("The API is down: its health check did not pass.");
        }

        return healthy;
    }

    public void Dispose() => client.Dispose();

    private async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(ProbeTimeout);
            var token = deadline.Token;
            using var response = await client.GetAsync(settings.ApiUrl + "/healthz", HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
            {
                return false;
            }

            await using var body = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[MaxProbeBytes + 1];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(length), token)) > 0)
            {
                length += read;
            }

            if (length > MaxProbeBytes)
            {
                return false;
            }

            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("db", out var db)
                && db.ValueKind == JsonValueKind.String
                && db.GetString() == "ok";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException)
        {
            // Refused, timed out, cut off, not JSON: Down. Nothing about the answer is logged.
            return false;
        }
    }

    private static async Task<bool> WaitForNextAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
