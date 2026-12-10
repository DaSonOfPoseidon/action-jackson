using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class CarInstallLengthValidatorTests
{
    [Fact]
    public void A_number_and_an_email_are_trimmed_and_the_email_lower_cased()
    {
        var result = CarInstallLengthValidator.Validate(new CarInstallLengthInput(" 12345678 ", " Pat@Example.COM "));

        Assert.True(result.Errors.IsValid);
        Assert.Equal(new CarInstallLengthRequest("12345678", "pat@example.com"), result.Request);
    }

    [Fact]
    public void A_missing_body_reports_both_fields()
    {
        var result = CarInstallLengthValidator.Validate(null);

        Assert.Null(result.Request);
        Assert.Contains("quoteNumber", result.Errors.Keys);
        Assert.Contains("email", result.Errors.Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("1234567a")]
    [InlineData("１２３４５６７８")]
    public void A_quote_number_is_exactly_eight_ascii_digits(string? number)
    {
        var result = CarInstallLengthValidator.Validate(new CarInstallLengthInput(number, "pat@example.com"));

        Assert.Equal(["quoteNumber"], result.Errors.Keys);
        Assert.Null(result.Request);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an email")]
    public void An_email_is_required_and_must_look_like_one(string? email)
    {
        var result = CarInstallLengthValidator.Validate(new CarInstallLengthInput("12345678", email));

        Assert.Equal(["email"], result.Errors.Keys);
        Assert.Null(result.Request);
    }
}
