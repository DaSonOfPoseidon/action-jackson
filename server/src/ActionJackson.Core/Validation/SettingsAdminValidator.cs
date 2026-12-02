namespace ActionJackson.Core.Validation;

// The body of PUT /api/admin/{site}/settings. ExpectedUpdatedAt is the version of the settings row the admin saw (every
// write moves it): the save lands only while the row is still that.
public sealed record SettingsPutInput(decimal? LaborRate, DateTimeOffset? ExpectedUpdatedAt);

public sealed record SettingsPut(decimal LaborRate, DateTimeOffset ExpectedUpdatedAt);

public static class SettingsPutValidator
{
    public const string RateSentence = "The labor rate must be over 0 and at most 9999.99, with at most 2 decimals.";

    public static ValidationErrors Validate(SettingsPutInput? input, out SettingsPut? put)
    {
        var errors = new ValidationErrors();
        put = null;

        if (input?.LaborRate is not { } rate)
        {
            errors.Add("laborRate", "Send the hourly labor rate.");
        }
        else if (!LaborRate.IsAcceptable(rate))
        {
            errors.Add("laborRate", RateSentence);
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the settings had when you opened them.");
        }

        if (errors.IsValid)
        {
            put = new SettingsPut(input!.LaborRate!.Value, input.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}
