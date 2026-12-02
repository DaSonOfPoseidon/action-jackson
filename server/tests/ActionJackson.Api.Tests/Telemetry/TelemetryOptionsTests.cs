using ActionJackson.Api.Tests.Business;
using ActionJackson.Api.Telemetry;
using ActionJackson.Data.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Telemetry;

public class TelemetryOptionsTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [Fact]
    public void The_defaults_are_valid()
    {
        var options = new TelemetryOptions();

        Assert.Null(options.Problem());
        Assert.Equal(183, options.RetentionDays);
        Assert.Equal(30, options.SentEmailDays);
        Assert.Equal(30, options.ReceiptDays);
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(3650, true)]
    [InlineData(6, false)]
    [InlineData(3651, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void Retention_days_are_7_to_3650(int days, bool valid) =>
        Assert.Equal(valid, new TelemetryOptions { RetentionDays = days }.Problem() is null);

    [Theory]
    [InlineData(1, true)]
    [InlineData(3650, true)]
    [InlineData(0, false)]
    [InlineData(3651, false)]
    public void Sent_email_and_receipt_days_are_1_to_3650(int days, bool valid)
    {
        Assert.Equal(valid, new TelemetryOptions { SentEmailDays = days }.Problem() is null);
        Assert.Equal(valid, new TelemetryOptions { ReceiptDays = days }.Problem() is null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_queue_that_cannot_hold_or_write_a_row_is_a_problem(int size)
    {
        Assert.NotNull(new TelemetryOptions { ChannelCapacity = size }.Problem());
        Assert.NotNull(new TelemetryOptions { BatchSize = size }.Problem());
    }

    [Fact]
    public void A_negative_start_delay_is_a_problem()
    {
        Assert.Null(new TelemetryOptions { RetentionStartDelay = TimeSpan.Zero }.Problem());
        Assert.NotNull(new TelemetryOptions { RetentionStartDelay = TimeSpan.FromSeconds(-1) }.Problem());
    }

    [DbFact]
    public void A_retention_below_7_days_stops_startup_and_names_the_setting()
    {
        var failure = Record.Exception(() =>
        {
            using var host = new FormsHost(database, services => services.Configure<TelemetryOptions>(options => options.RetentionDays = 6));
        });

        Assert.NotNull(failure);
        Assert.Contains("Telemetry:RetentionDays", Messages(failure), StringComparison.Ordinal);
    }

    private static string Messages(Exception exception)
    {
        var text = new System.Text.StringBuilder();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            text.AppendLine(e.Message);
        }

        return text.ToString();
    }
}
