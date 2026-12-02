namespace ActionJackson.Core.Telemetry;

// The web vitals a beacon may report and the bounds of their values. The table core.web_vitals holds the same five
// names in a check constraint, and numeric(12,3) for the value.
public static class VitalValue
{
    public const string Lcp = "LCP";
    public const string Inp = "INP";
    public const string Cls = "CLS";
    public const string Fcp = "FCP";
    public const string Ttfb = "TTFB";

    // The times are milliseconds: ten minutes is already far past anything a page can measure.
    public const double MaxMilliseconds = 600_000;

    // A layout shift score. Real ones are far below 10.
    public const double MaxCumulativeShift = 100;

    public static IReadOnlyList<string> Metrics { get; } = [Lcp, Inp, Cls, Fcp, Ttfb];

    // Exactly one of the five, upper case. The metric is client input and is never case-folded.
    public static bool IsMetric(string? metric) => metric is not null && Metrics.Contains(metric, StringComparer.Ordinal);

    // The stored value: finite, 0 or more, at most the metric's bound, rounded once to 3 decimals, away from zero.
    // The bound is checked on the value as sent, before rounding.
    public static bool TryNormalize(string? metric, double value, out decimal normalized)
    {
        normalized = 0;
        if (!IsMetric(metric) || !double.IsFinite(value) || value < 0)
        {
            return false;
        }

        var max = string.Equals(metric, Cls, StringComparison.Ordinal) ? MaxCumulativeShift : MaxMilliseconds;
        if (value > max)
        {
            return false;
        }

        // Positive here (negative zero compares equal to 0 and converts to 0), and at most 600000: it fits a decimal.
        normalized = Math.Round((decimal)value, 3, MidpointRounding.AwayFromZero);
        return true;
    }
}
