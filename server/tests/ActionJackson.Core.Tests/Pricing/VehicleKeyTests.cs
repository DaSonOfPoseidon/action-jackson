using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Tests.Pricing;

public class VehicleKeyTests
{
    [Theory]
    [InlineData("F-150", "f150")]
    [InlineData("f 150", "f150")]
    [InlineData("F150", "f150")]
    [InlineData("  Mercedes-Benz ", "mercedesbenz")]
    [InlineData("Civic  Si", "civicsi")]
    [InlineData("CR-V", "crv")]
    [InlineData("3 Series", "3series")]
    [InlineData("1,500", "1500")]
    public void Spacing_punctuation_and_case_do_not_make_another_key(string text, string expected) =>
        Assert.Equal(expected, VehicleKey.Normalize(text));

    [Fact]
    public void An_accented_letter_and_its_decomposed_spelling_are_the_plain_letter()
    {
        // Precomposed, and "e" followed by a combining diaeresis: string.Normalize does nothing under InvariantGlobalization,
        // so the key folds them itself.
        Assert.Equal("citroen", VehicleKey.Normalize("Citro\u00EBn"));
        Assert.Equal("citroen", VehicleKey.Normalize("Citroe\u0308n"));
        Assert.Equal("skoda", VehicleKey.Normalize("\u0160koda"));
        Assert.Equal("nunez", VehicleKey.Normalize("N\u00FA\u00F1ez"));
    }

    [Fact]
    public void Full_width_letters_and_digits_are_their_ascii_form()
    {
        Assert.Equal("f150", VehicleKey.Normalize("\uFF26\uFF0D\uFF11\uFF15\uFF10"));
    }

    [Fact]
    public void Letters_with_no_ascii_form_are_kept_lower_cased()
    {
        Assert.Equal("\u00F8re", VehicleKey.Normalize("\u00D8re"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData("!?.")]
    public void A_text_with_no_letter_or_digit_has_an_empty_key(string? text) =>
        Assert.Equal("", VehicleKey.Normalize(text));
}
