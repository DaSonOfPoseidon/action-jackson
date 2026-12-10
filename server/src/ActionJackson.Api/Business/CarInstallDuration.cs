using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Pricing;
using ActionJackson.Data;

namespace ActionJackson.Api.Business;

// The length of a car install booked against a quote: reads the quote's stored services and vehicle, the site's times
// (core.settings) and the vehicle's price entries, and asks Core's CarInstallLength (the one rule). Read-only. Every read goes
// through the car context, so it is in that context's transaction or snapshot: the booking calls it inside its own, so a change
// applies to the next booking and never to one already made.
internal static class CarInstallDuration
{
    public static async Task<TimeSpan> ForQuoteAsync(BusinessDbContext db, string quoteDetails, CancellationToken cancellationToken)
    {
        var options = CarOptions.Instance;
        var limits = options.Limits.Booking;
        var (services, vehicle) = ReadDetails(quoteDetails);

        // A quote whose stored services cannot be read (a hand-edited row) takes the contract's default time for one service, as
        // an install did before the length was derived.
        if (services.Count == 0)
        {
            return TimeSpan.FromMinutes(CarInstallLength.Minutes([(limits.InstallMinutes!.Default, 0)], limits.DurationMinutes));
        }

        var settings = await CarPricing.SettingsTextAsync(db, Site.Car, cancellationToken);
        var times = CarInstallLength.BaseMinutes(settings, options.Quote.Services, limits.InstallMinutes!);

        var entries = new List<VehiclePriceEntry>();
        if (vehicle is { } found)
        {
            var makeKey = VehicleKey.Normalize(found.Make);
            var modelKey = VehicleKey.Normalize(found.Model);
            if (makeKey.Length > 0 && modelKey.Length > 0)
            {
                entries = await CarPricing.LoadAdjustmentsAsync(db, makeKey, modelKey, cancellationToken);
            }
        }

        return TimeSpan.FromMinutes(CarInstallLength.For(vehicle?.Year ?? 0, services, times, entries, limits));
    }

    // The services and the vehicle as the car quote's create stored them (CarQuoteDetails, camelCase). Anything that is not that
    // shape reads as nothing.
    private static (List<string> Services, (int Year, string Make, string Model)? Vehicle) ReadDetails(string json)
    {
        var services = new List<string>();
        (int, string, string)? vehicle = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (services, vehicle);
            }

            if (root.TryGetProperty("services", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value)
                    {
                        services.Add(value);
                    }
                }
            }

            if (root.TryGetProperty("vehicle", out var car)
                && car.ValueKind == JsonValueKind.Object
                && car.TryGetProperty("year", out var year) && year.ValueKind == JsonValueKind.Number && year.TryGetInt32(out var yearValue)
                && car.TryGetProperty("make", out var make) && make.ValueKind == JsonValueKind.String
                && car.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String)
            {
                vehicle = (yearValue, make.GetString()!, model.GetString()!);
            }
        }
        catch (JsonException)
        {
            // Nothing readable.
        }

        return (services, vehicle);
    }
}
