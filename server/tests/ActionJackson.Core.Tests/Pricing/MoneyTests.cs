using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Tests.Pricing;

public class MoneyTests
{
    [Theory]
    [InlineData("0.025", "0.03")]
    [InlineData("0.024", "0.02")]
    [InlineData("5.025", "5.03")]
    [InlineData("5.035", "5.04")]
    [InlineData("2.5", "2.50")]
    [InlineData("59.1625", "59.16")]
    [InlineData("0", "0.00")]
    public void Rounds_to_cents_with_a_midpoint_away_from_zero(string amount, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Money.Round(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void A_negative_midpoint_also_goes_away_from_zero()
    {
        Assert.Equal(-0.03m, Money.Round(-0.025m));
    }

    [Fact]
    public void The_largest_amount_is_what_a_numeric_12_2_column_holds()
    {
        Assert.Equal(9_999_999_999.99m, Money.Max);
    }
}
