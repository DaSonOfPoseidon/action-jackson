namespace ActionJackson.Core.Pricing;

// The car site's instant price of a vehicle, after the reading: normalize the make and model to their keys, ask for the entries of
// those keys and the labor rate, and ask VehiclePricing (the one decision; the amounts are QuoteCalculator's). The API reads them
// from the database (a car quote's create and its calculate both come here) and the edge from the snapshot, through `load`, so the
// two cannot price a vehicle differently.
public static class CarQuotePricing
{
    // The price for this vehicle, services and equipment answer, or a request (not priced) when the list does not cover all of it.
    // Nothing it cannot price is an error. `load` is called with the make and model keys only when the answer could be a price (the
    // equipment is "we-supply" and both keys are not empty), and gives the entries of the make and model (active or not) and the car
    // labor rate.
    public static async Task<VehiclePriceResult> PriceAsync(
        int year,
        string make,
        string model,
        IReadOnlyList<string> services,
        string equipment,
        Func<string, string, CancellationToken, Task<(IReadOnlyList<VehiclePriceEntry> Entries, decimal? Rate)>> load,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        var makeKey = VehicleKey.Normalize(make);
        var modelKey = VehicleKey.Normalize(model);
        if (equipment != VehiclePricing.WeSupply || makeKey.Length == 0 || modelKey.Length == 0)
        {
            return VehiclePriceResult.Request;
        }

        var (entries, rate) = await load(makeKey, modelKey, cancellationToken);
        if (entries.Count == 0)
        {
            return VehiclePriceResult.Request;
        }

        return VehiclePricing.Price(year, services, equipment, entries, CarOptions.Instance.Quote.Services, rate);
    }
}
