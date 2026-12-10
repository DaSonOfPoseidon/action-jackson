using System.Text.Json;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Booking;

// How long a car install takes: the one copy, read by the booking, the length endpoint and the admin's settings page. The customer
// never chooses it. It is the sum, over the services of the quote, of the service's time (the car row of core.settings, key
// installMinutes) plus the vehicle's adjustment for that service (the vehicle price entry that applies), each service at least 0,
// rounded up to the whole hour and held to the contract's range (60 to 480 minutes: an install never fails to book because of its
// length). Pure: the callers read the settings and the entries.
public static class CarInstallLength
{
    // A service with no usable stored time takes the contract's default. The time of every contract service, in contract order,
    // from the settings text (null or text that is not a JSON object with an installMinutes object counts as nothing stored). A
    // value that is not a whole number of minutes the limit allows (a text, a decimal, a negative, 7 minutes, 600) counts as
    // missing too, so a hand-edited row never breaks a booking.
    public static IReadOnlyDictionary<string, int> BaseMinutes(string? settingsJson, IReadOnlyList<Option> services, BaseMinutesLimit limit)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(limit);
        var times = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonElement stored = default;
        var hasStored = false;
        if (!string.IsNullOrWhiteSpace(settingsJson))
        {
            try
            {
                using var document = JsonDocument.Parse(settingsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("installMinutes", out var found)
                    && found.ValueKind == JsonValueKind.Object)
                {
                    stored = found.Clone();
                    hasStored = true;
                }
            }
            catch (JsonException)
            {
                // Nothing usable stored: every service takes the default.
            }
        }

        foreach (var service in services)
        {
            var minutes = limit.Default;
            if (hasStored
                && stored.TryGetProperty(service.Value, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var whole)
                && limit.Allows(whole))
            {
                minutes = whole;
            }

            times[service.Value] = minutes;
        }

        return times;
    }

    // The sum of (time + adjustment, at least 0) for each service, rounded up to the whole hour, then held to the range.
    public static int Minutes(IEnumerable<(int BaseMinutes, int AdjustMinutes)> services, IntRange range)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(range);
        long total = 0;
        foreach (var (baseMinutes, adjustMinutes) in services)
        {
            total += Math.Max(0L, (long)baseMinutes + adjustMinutes);
        }

        var hours = (total + 59) / 60;
        return (int)Math.Clamp(hours * 60, range.Min, range.Max);
    }

    // The length of the install for a vehicle of this year and the services chosen (each counted once). `entries` are the rows of the
    // vehicle's make and model. The entry that applies to a service is the one the public price would pick (VehiclePricing.Pick),
    // whether or not it can be priced now: a part turned off does not take away its time. No entry means no adjustment.
    public static int For(
        int year,
        IEnumerable<string> chosenServices,
        IReadOnlyDictionary<string, int> baseMinutes,
        IReadOnlyList<VehiclePriceEntry> entries,
        BookingLimits limits)
    {
        ArgumentNullException.ThrowIfNull(chosenServices);
        ArgumentNullException.ThrowIfNull(baseMinutes);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(limits);
        var parts = chosenServices
            .Distinct(StringComparer.Ordinal)
            .Select(service => (
                baseMinutes.TryGetValue(service, out var minutes) ? minutes : limits.InstallMinutes!.Default,
                VehiclePricing.Pick(entries, service, year)?.InstallMinutesAdjust ?? 0));
        return Minutes(parts, limits.DurationMinutes);
    }
}
