using ActionJackson.Api.Tests.Business;
using ActionJackson.Api.Tests.Platform;
using ActionJackson.Api.Telemetry;
using ActionJackson.Data.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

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

    [Fact]
    public async Task A_retention_below_7_days_stops_startup_and_names_the_setting()
    {
        var failure = await StartupFailure.OfAsync(
            services => services.AddTelemetry(),
            new Dictionary<string, string?> { ["Telemetry:RetentionDays"] = "6" });

        Assert.Contains("Telemetry:RetentionDays", StartupFailure.Messages(failure), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_default_settings_start()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddTelemetry();
        using var host = builder.Build();

        await host.StartAsync();
        await host.StopAsync();
    }

    // The deployed Program registers the validator, so the startup check above is the one that runs there.
    [DbFact]
    public void The_program_registers_the_telemetry_validator()
    {
        using var host = new FormsHost(database);

        Assert.Contains(host.Services.GetServices<IValidateOptions<TelemetryOptions>>(), validator => validator is TelemetryOptionsValidator);
    }
}
