using System.Globalization;
using ActionJackson.Core.Telemetry;

namespace ActionJackson.Core.Tests.Telemetry;

public class VitalValueTests
{
    [Theory]
    [InlineData("LCP")]
    [InlineData("INP")]
    [InlineData("CLS")]
    [InlineData("FCP")]
    [InlineData("TTFB")]
    public void The_five_metrics_are_known(string metric) => Assert.True(VitalValue.IsMetric(metric));

    [Theory]
    [InlineData("lcp")]
    [InlineData("Lcp")]
    [InlineData("FID")]
    [InlineData("")]
    [InlineData(" LCP")]
    [InlineData(null)]
    public void Any_other_metric_is_unknown(string? metric) => Assert.False(VitalValue.IsMetric(metric));

    [Theory]
    [InlineData("LCP", 0, "0")]
    [InlineData("LCP", 1234.5678, "1234.568")]
    [InlineData("LCP", 600000, "600000")]
    [InlineData("TTFB", 12, "12")]
    [InlineData("CLS", 0.12345, "0.123")]
    [InlineData("CLS", 0.0005, "0.001")]
    [InlineData("CLS", 0.00049, "0")]
    [InlineData("CLS", 100, "100")]
    public void A_value_in_range_is_rounded_once_to_three_decimals(string metric, double value, string expected)
    {
        Assert.True(VitalValue.TryNormalize(metric, value, out var normalized));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), normalized);
    }

    [Theory]
    [InlineData("LCP", -0.001)]
    [InlineData("LCP", 600000.001)]
    [InlineData("INP", 1e12)]
    [InlineData("CLS", 100.001)]
    [InlineData("CLS", 600000)]
    [InlineData("LCP", double.NaN)]
    [InlineData("LCP", double.PositiveInfinity)]
    [InlineData("LCP", double.NegativeInfinity)]
    [InlineData("nope", 1)]
    public void A_value_out_of_range_is_refused(string metric, double value) =>
        Assert.False(VitalValue.TryNormalize(metric, value, out _));

    [Fact]
    public void Negative_zero_is_zero()
    {
        Assert.True(VitalValue.TryNormalize("CLS", -0.0, out var normalized));
        Assert.Equal(0m, normalized);
    }
}
