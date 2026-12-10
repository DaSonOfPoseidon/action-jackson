using System.Text.RegularExpressions;

namespace ActionJackson.Core.Validation;

// The quote number and email of a length request, checked as a booking checks them: a quote number is exactly 8 ASCII digits
// and the email is trimmed and lower-cased. Pure. Whether the quote exists, is the customer's and is a car install is the
// endpoint's question, and one answer covers all of it.
public sealed record CarInstallLengthRequest(string QuoteNumber, string Email);

public sealed record CarInstallLengthValidation(ValidationErrors Errors, CarInstallLengthRequest? Request);

public static partial class CarInstallLengthValidator
{
    public static CarInstallLengthValidation Validate(CarInstallLengthInput? input)
    {
        var errors = new ValidationErrors();
        var quoteNumber = input?.QuoteNumber?.Trim();
        if (quoteNumber is null || !QuoteNumberShape().IsMatch(quoteNumber))
        {
            errors.Add("quoteNumber", "Quote number must be exactly 8 digits.");
        }

        CustomerRules.ValidateEmail(errors, "email", input?.Email);
        return errors.IsValid
            ? new CarInstallLengthValidation(errors, new CarInstallLengthRequest(quoteNumber!, CustomerRules.NormalizeEmail(input!.Email!)))
            : new CarInstallLengthValidation(errors, null);
    }

    [GeneratedRegex("^[0-9]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteNumberShape();
}
