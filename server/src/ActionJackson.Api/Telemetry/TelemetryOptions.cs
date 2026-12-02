namespace ActionJackson.Api.Telemetry;

// Telemetry:* settings (environment Telemetry__RetentionDays and so on). Every value has a default, and one out of its
// range stops startup.
public sealed class TelemetryOptions
{
    public const string Section = "Telemetry";
    public const int MinRetentionDays = 7;
    public const int MaxDays = 3650;

    // Rows waiting for the writer. When it is full, new rows are dropped (and counted), never awaited.
    public int ChannelCapacity { get; set; } = 10_000;

    // How long the writer lets rows pile up before it writes them.
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; set; } = 500;

    // Page views, web vitals and request metrics older than this are deleted, and so are the browser and server errors
    // not seen for this long.
    public int RetentionDays { get; set; } = 183;

    // Sent emails older than this are deleted. A Pending or Failed email is never deleted.
    public int SentEmailDays { get; set; } = 30;

    // Idempotency receipts older than this are deleted. A client retries within minutes, never after weeks.
    public int ReceiptDays { get; set; } = 30;

    // How long after the API starts the first retention run waits, so it never competes with the start-up burst
    // (the first requests, the sender, the writers). Then it runs every 24 hours.
    public TimeSpan RetentionStartDelay { get; set; } = TimeSpan.FromSeconds(30);

    // Rows one DELETE statement of the retention run may remove. A big delete holds locks and writes a lot of log at
    // once; a loop of small ones does not.
    public int DeleteBatchSize { get; set; } = 5000;

    // The first problem with these settings, or null. Shown at startup, so it names the setting.
    public string? Problem()
    {
        if (RetentionDays is < MinRetentionDays or > MaxDays)
        {
            return $"Telemetry:RetentionDays must be {MinRetentionDays} to {MaxDays}.";
        }

        if (SentEmailDays is < 1 or > MaxDays)
        {
            return $"Telemetry:SentEmailDays must be 1 to {MaxDays}.";
        }

        if (ReceiptDays is < 1 or > MaxDays)
        {
            return $"Telemetry:ReceiptDays must be 1 to {MaxDays}.";
        }

        if (ChannelCapacity < 1 || BatchSize < 1 || DeleteBatchSize < 1)
        {
            return "Telemetry:ChannelCapacity, Telemetry:BatchSize and Telemetry:DeleteBatchSize must be at least 1.";
        }

        if (RetentionStartDelay < TimeSpan.Zero)
        {
            return "Telemetry:RetentionStartDelay must not be negative.";
        }

        return FlushInterval <= TimeSpan.Zero ? "Telemetry:FlushInterval must be more than zero." : null;
    }
}
