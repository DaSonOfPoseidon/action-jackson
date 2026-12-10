using System.Globalization;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class SettingsAdminValidatorTests
{
    private static readonly DateTimeOffset Version = new(2026, 11, 20, 15, 30, 12, TimeSpan.Zero);

    [Theory]
    [InlineData("0.01")]
    [InlineData("50")]
    [InlineData("47.33")]
    [InlineData("9999.99")]
    public void A_rate_over_zero_with_at_most_two_decimals_up_to_9999_99_is_accepted(string text)
    {
        var rate = decimal.Parse(text, CultureInfo.InvariantCulture);

        var errors = SettingsPutValidator.Validate(new SettingsPutInput(rate, Version), Site.Lan, out var put);

        Assert.True(errors.IsValid);
        Assert.Equal(new SettingsPut(rate, Version), put);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("47.333")]
    [InlineData("10000")]
    [InlineData("10000.00")]
    [InlineData("9999.991")]
    public void A_rate_that_is_not_dollars_and_cents_in_range_is_refused(string text)
    {
        var rate = decimal.Parse(text, CultureInfo.InvariantCulture);

        var errors = SettingsPutValidator.Validate(new SettingsPutInput(rate, Version), Site.Lan, out var put);

        Assert.Equal(["laborRate"], errors.Keys);
        Assert.Null(put);
    }

    [Fact]
    public void A_missing_rate_or_version_is_refused_by_name()
    {
        Assert.Equal(["laborRate", "expectedUpdatedAt"], SettingsPutValidator.Validate(new SettingsPutInput(null, null), Site.Lan, out _).Keys);
        Assert.Equal(["laborRate", "expectedUpdatedAt"], SettingsPutValidator.Validate(null, Site.Lan, out _).Keys);
    }

    [Fact]
    public void A_rate_the_form_accepts_is_one_the_reader_accepts()
    {
        // The save's limit is tighter than the reader's (which takes anything a numeric(12,2) holds): never the other way.
        foreach (var rate in new[] { 0.01m, 50m, 9999.99m })
        {
            Assert.True(LaborRate.IsAcceptable(rate));
            Assert.True(LaborRate.IsUsable(rate));
        }

        Assert.False(LaborRate.IsAcceptable(10000m));
        Assert.True(LaborRate.IsUsable(10000m));
    }

    private static SettingsPutInput Car(Dictionary<string, decimal?>? times) => new(50m, Version, times);

    [Fact]
    public void Install_times_are_optional_and_a_save_without_them_carries_none()
    {
        var errors = SettingsPutValidator.Validate(Car(null), Site.Car, out var put);

        Assert.True(errors.IsValid);
        Assert.Null(put!.InstallMinutes);
    }

    [Fact]
    public void Install_times_of_contract_services_are_taken_and_a_service_left_out_is_left_out()
    {
        var errors = SettingsPutValidator.Validate(Car(new() { ["car-audio"] = 90m, ["security"] = 0m, ["lighting"] = 480m }), Site.Car, out var put);

        Assert.True(errors.IsValid);
        Assert.Equal(new Dictionary<string, int> { ["car-audio"] = 90, ["security"] = 0, ["lighting"] = 480 }, put!.InstallMinutes);
    }

    [Fact]
    public void An_empty_set_of_times_is_valid_and_changes_nothing()
    {
        Assert.True(SettingsPutValidator.Validate(Car([]), Site.Car, out var put).IsValid);
        Assert.Empty(put!.InstallMinutes!);
    }

    [Theory]
    [InlineData("-15")]
    [InlineData("7")]
    [InlineData("100")]
    [InlineData("495")]
    [InlineData("481")]
    [InlineData("90.5")]
    [InlineData("7922816251426433759354395033")]
    public void A_time_that_is_not_whole_steps_in_range_is_refused_on_its_service(string text)
    {
        var minutes = decimal.Parse(text, CultureInfo.InvariantCulture);

        var errors = SettingsPutValidator.Validate(Car(new() { ["remote-start"] = minutes }), Site.Car, out var put);

        Assert.Equal(["installMinutes.remote-start"], errors.Keys);
        Assert.Null(put);
    }

    [Fact]
    public void A_null_time_and_an_unknown_service_are_refused_without_echoing_the_key()
    {
        var errors = SettingsPutValidator.Validate(Car(new() { ["car-audio"] = null, ["<script>"] = 60m }), Site.Car, out _);

        Assert.Equal(["installMinutes", "installMinutes.car-audio"], errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Lan_takes_no_install_times_even_an_empty_set()
    {
        Assert.Equal(["installMinutes"], SettingsPutValidator.Validate(Car([]), Site.Lan, out var put).Keys);
        Assert.Null(put);
    }
}
