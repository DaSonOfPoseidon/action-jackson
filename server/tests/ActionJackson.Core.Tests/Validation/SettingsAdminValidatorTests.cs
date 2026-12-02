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

        var errors = SettingsPutValidator.Validate(new SettingsPutInput(rate, Version), out var put);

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

        var errors = SettingsPutValidator.Validate(new SettingsPutInput(rate, Version), out var put);

        Assert.Equal(["laborRate"], errors.Keys);
        Assert.Null(put);
    }

    [Fact]
    public void A_missing_rate_or_version_is_refused_by_name()
    {
        Assert.Equal(["laborRate", "expectedUpdatedAt"], SettingsPutValidator.Validate(new SettingsPutInput(null, null), out _).Keys);
        Assert.Equal(["laborRate", "expectedUpdatedAt"], SettingsPutValidator.Validate(null, out _).Keys);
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
}
