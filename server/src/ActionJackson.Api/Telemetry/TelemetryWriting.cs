using ActionJackson.Api.Platform;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Telemetry;

// One page view or one web vital waiting to be written (exactly one of the two is set).
public readonly record struct TelemetryRow(PageView? View, WebVital? Vital);

// The queue between the beacon endpoint and its writer: when it is full the new rows are dropped, never awaited.
public sealed class TelemetryQueue(IOptions<TelemetryOptions> options) : BatchQueue<TelemetryRow>(options.Value.ChannelCapacity);

// Writes the queued page views and web vitals in batches. Its FlushAsync is how a test waits for them.
public sealed class TelemetryWriter(
    TelemetryQueue queue,
    IServiceScopeFactory scopes,
    IOptions<TelemetryOptions> options,
    ILogger<TelemetryWriter> logger)
    : BatchWriter<TelemetryRow>(queue, scopes, options.Value.FlushInterval, options.Value.BatchSize, logger, "telemetry rows")
{
    protected override void Add(CoreDbContext db, List<TelemetryRow> batch)
    {
        foreach (var row in batch)
        {
            if (row.View is not null)
            {
                db.PageViews.Add(row.View);
            }

            if (row.Vital is not null)
            {
                db.WebVitals.Add(row.Vital);
            }
        }
    }
}
