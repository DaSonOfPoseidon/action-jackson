using System.Diagnostics;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Platform;

public sealed class RequestMetricsOptions
{
    public const string Section = "RequestMetrics";

    // Rows waiting for the writer. When it is full, new rows are dropped (and counted), never awaited.
    public int ChannelCapacity { get; set; } = 10_000;

    // How long the writer lets rows pile up before it writes them.
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; set; } = 500;
}

// The queue of request metrics, sized by RequestMetricsOptions (see BatchQueue).
public sealed class RequestMetricsQueue(IOptions<RequestMetricsOptions> options)
    : BatchQueue<RequestMetric>(options.Value.ChannelCapacity);

// Times every request and queues one row for it. It never touches the database.
public sealed class RequestMetricsMiddleware(RequestDelegate next, RequestMetricsQueue queue)
{
    // numeric(10,2) holds up to 99,999,999.99.
    internal const decimal MaxDurationMs = 99_999_999.99m;
    internal const int MaxRoute = 512;
    private const string Healthz = "/healthz";
    private const string Other = "OTHER";

    public async Task InvokeAsync(HttpContext context)
    {
        var at = DateTimeOffset.UtcNow;
        var started = Stopwatch.GetTimestamp();
        int? thrownStatus = null;
        try
        {
            await next(context);
        }
        catch (Exception e)
        {
            // The outer exception handler decides the real response; this is what it will be.
            thrownStatus = e is OperationCanceledException && context.RequestAborted.IsCancellationRequested
                ? 499
                : StatusCodes.Status500InternalServerError;
            throw;
        }
        finally
        {
            Record(context, at, Stopwatch.GetElapsedTime(started), thrownStatus);
        }
    }

    private void Record(HttpContext context, DateTimeOffset at, TimeSpan elapsed, int? thrownStatus)
    {
        try
        {
            // The route template, never the raw path, so the number of distinct routes stays bounded.
            var route = ErrorFingerprint.RouteOf(context.GetEndpoint());

            // Monitoring polls /healthz constantly; routing is case-insensitive, so match the template.
            if (string.Equals(route, Healthz, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var status = thrownStatus ?? context.Response.StatusCode;
            queue.Enqueue(new RequestMetric
            {
                At = at,
                Method = Method(context.Request.Method),
                Route = route.Length > MaxRoute ? route[..MaxRoute] : route,
                Status = (short)Math.Clamp(status, 100, 599),
                DurationMs = Duration(elapsed),
            });
        }
        catch (Exception)
        {
            // Metrics must never fail a request.
        }
    }

    // A known method, or OTHER: the method is client input and would otherwise be a free-form value.
    private static string Method(string method) =>
        IsKnown(method) ? HttpMethods.GetCanonicalizedValue(method) : Other;

    private static bool IsKnown(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsPost(method) || HttpMethods.IsPut(method)
        || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method) || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method) || HttpMethods.IsConnect(method);

    internal static decimal Duration(TimeSpan elapsed) =>
        Math.Min(MaxDurationMs, Math.Round((decimal)elapsed.TotalMilliseconds, 2, MidpointRounding.AwayFromZero));
}

// Writes queued request metrics in batches, off the request path (see BatchWriter).
public sealed class RequestMetricsWriter(
    RequestMetricsQueue queue,
    IServiceScopeFactory scopes,
    IOptions<RequestMetricsOptions> options,
    ILogger<RequestMetricsWriter> logger)
    : BatchWriter<RequestMetric>(queue, scopes, options.Value.FlushInterval, options.Value.BatchSize, logger, "request metrics")
{
    protected override void Add(CoreDbContext db, List<RequestMetric> batch) => db.RequestMetrics.AddRange(batch);
}
