namespace ActionJackson.Core.Validation;

// The body of PUT /api/admin/{site}/settings. ExpectedUpdatedAt is the version of the settings row the admin saw (every
// write moves it): the save lands only while the row is still that. InstallMinutes is the car site's: the base time of a car
// install for the services it names (a service left out keeps its time), whole minutes.
public sealed record SettingsPutInput(
    decimal? LaborRate,
    DateTimeOffset? ExpectedUpdatedAt,
    Dictionary<string, decimal?>? InstallMinutes = null);

public sealed record SettingsPut(
    decimal LaborRate,
    DateTimeOffset ExpectedUpdatedAt,
    IReadOnlyDictionary<string, int>? InstallMinutes = null);

public static class SettingsPutValidator
{
    public const string RateSentence = "The labor rate must be over 0 and at most 9999.99, with at most 2 decimals.";
    public const string LanInstallSentence = "Install times are set on the car site only.";

    public static ValidationErrors Validate(SettingsPutInput? input, Site site, out SettingsPut? put)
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

        var times = ValidateInstallMinutes(errors, input?.InstallMinutes, site);
        if (errors.IsValid)
        {
            put = new SettingsPut(input!.LaborRate!.Value, input.ExpectedUpdatedAt!.Value, times);
        }

        return errors;
    }

    // Absent is fine (the times are left as they are). Present, only for car, only for a service of the contract (an unknown
    // key is one error on installMinutes, never the client's text as a path), each value a whole number of minutes that the
    // contract's limit allows.
    private static Dictionary<string, int>? ValidateInstallMinutes(ValidationErrors errors, Dictionary<string, decimal?>? sent, Site site)
    {
        if (sent is null)
        {
            return null;
        }

        if (site != Site.Car)
        {
            errors.Add("installMinutes", LanInstallSentence);
            return null;
        }

        var options = CarOptions.Instance;
        var limit = options.Limits.Booking.InstallMinutes!;
        var times = new Dictionary<string, int>(StringComparer.Ordinal);
        if (sent.Keys.Any(key => !options.Quote.Services.Has(key)))
        {
            errors.Add("installMinutes", "Install times are for the services of the car site only.");
        }

        foreach (var service in options.Quote.Services)
        {
            if (!sent.TryGetValue(service.Value, out var value))
            {
                continue;
            }

            var path = $"installMinutes.{service.Value}";
            if (value is not { } minutes)
            {
                errors.Add(path, "Send the minutes.");
            }
            else if (minutes != decimal.Truncate(minutes) || !limit.Allows((int)Math.Clamp(minutes, int.MinValue, int.MaxValue)))
            {
                errors.Add(path, $"The time must be a whole number of minutes from {limit.Min} to {limit.Max}, in steps of {limit.Step}.");
            }
            else
            {
                times[service.Value] = (int)minutes;
            }
        }

        return times;
    }
}
