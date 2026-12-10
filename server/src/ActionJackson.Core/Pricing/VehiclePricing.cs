using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Pricing;

// A part of a vehicle price: a catalog item of the car site, and how many of it.
public sealed record VehiclePriceItem(BuilderItem Item, decimal Quantity);

// One row of the car site's vehicle price list, for one make and model (the caller reads the rows of the vehicle's make and
// model keys): a service, the model years it covers (both ends included), the labor hours and the parts.
public sealed record VehiclePriceEntry(
    Guid Id,
    string Service,
    int YearFrom,
    int YearTo,
    decimal LaborHours,
    bool IsActive,
    IReadOnlyList<VehiclePriceItem> Parts,
    int InstallMinutesAdjust = 0);

// Calculation is null when the vehicle is not priced: a request that the admin prices by hand.
public sealed record VehiclePriceResult(bool Priced, CustomQuoteCalculation? Calculation)
{
    public static VehiclePriceResult Request { get; } = new(false, null);
}

// The instant price of a listed vehicle. Pure: the caller reads the rows, this decides. The amounts are QuoteCalculator's
// (CalculateCustom, rounded by Money.Round), never a second calculation. Anything it cannot price completely is a request:
// there is never a partial price and never an error, since a customer asked for a quote and the admin can still answer it.
public static class VehiclePricing
{
    // The equipment answer that means "we bring the parts": the only one that is priced from the list.
    public const string WeSupply = "we-supply";

    public const string LaborPrefix = "Labor: ";

    // Priced only when the customer wants us to supply the parts and every chosen service has exactly one active entry that
    // holds the year, each of which can be priced now. Lines are in the order of the contract's services, an entry's parts by
    // catalog code, then its labor.
    public static VehiclePriceResult Price(
        int year,
        IReadOnlyList<string> chosenServices,
        string? equipment,
        IReadOnlyList<VehiclePriceEntry> entries,
        IReadOnlyList<Option> services,
        decimal? laborRate)
    {
        ArgumentNullException.ThrowIfNull(chosenServices);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(services);
        if (!string.Equals(equipment, WeSupply, StringComparison.Ordinal) || chosenServices.Count == 0)
        {
            return VehiclePriceResult.Request;
        }

        // A service the contract does not list cannot be priced.
        if (chosenServices.Any(service => !services.Has(service)))
        {
            return VehiclePriceResult.Request;
        }

        var lines = new List<CustomLine>();
        foreach (var service in services.Where(option => chosenServices.Contains(option.Value, StringComparer.Ordinal)))
        {
            var match = Pick(entries, service.Value, year);
            if (match is null || Problem(match, laborRate) is not null)
            {
                return VehiclePriceResult.Request;
            }

            lines.AddRange(LinesOf(match, service.Label));
        }

        try
        {
            var calculation = QuoteCalculator.CalculateCustom(new PriceBook([]), QuoteKinds.CarInstall, lines, 0m, laborRate);

            // A total of 0 is not a price.
            return calculation.Total > 0m ? new VehiclePriceResult(true, calculation) : VehiclePriceResult.Request;
        }
        catch (QuoteAmountTooLargeException)
        {
            return VehiclePriceResult.Request;
        }
    }

    // An entry's lines: its parts by catalog code, then one labor line when it has hours.
    private static List<CustomLine> LinesOf(VehiclePriceEntry entry, string serviceLabel)
    {
        var lines = new List<CustomLine>();
        foreach (var part in entry.Parts.OrderBy(part => part.Item.Code, StringComparer.Ordinal))
        {
            lines.Add(new CustomCatalogLine(part.Item.ToEntry(), part.Quantity));
        }

        if (entry.LaborHours > 0m)
        {
            lines.Add(new CustomLaborLine(LaborPrefix + serviceLabel, entry.LaborHours));
        }

        return lines;
    }

    // The entry that applies to a service for a vehicle of this year: the one active entry of the service that holds the year, or null
    // when there is none or more than one. The one copy: the price and the install's length both ask it (the length does not care
    // whether the entry can be priced now).
    public static VehiclePriceEntry? Pick(IEnumerable<VehiclePriceEntry> entries, string service, int year)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var matches = entries
            .Where(entry => entry.IsActive && string.Equals(entry.Service, service, StringComparison.Ordinal) && Holds(entry, year))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public static bool Holds(VehiclePriceEntry entry, int year) => year >= entry.YearFrom && year <= entry.YearTo;

    // How an entry is named in a sentence: "2018-2022 Honda Civic (Car audio)", with an en dash, or "2020 Honda Civic (Car audio)"
    // for one year. The one copy: the overlap refusal and the catalog's delete refusal both say it.
    public static string Describe(int yearFrom, int yearTo, string make, string model, string serviceLabel)
    {
        var years = yearFrom == yearTo
            ? yearFrom.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : $"{yearFrom.ToString(System.Globalization.CultureInfo.InvariantCulture)}–{yearTo.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        return $"{years} {make} {model} ({serviceLabel})";
    }

    // Why an entry cannot be priced now, or null when it can: the one copy, read by the matcher and by the admin's detail.
    public static string? Problem(VehiclePriceEntry entry, decimal? laborRate)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.IsActive)
        {
            return "This price is turned off.";
        }

        foreach (var part in entry.Parts.OrderBy(part => part.Item.Code, StringComparer.Ordinal))
        {
            if (!part.Item.IsActive)
            {
                return $"The part {part.Item.Code} is turned off in the catalog.";
            }

            if (!part.Item.IsLineable)
            {
                return $"The part {part.Item.Code} can't be put on a quote.";
            }
        }

        if (entry.Parts.Count == 0 && entry.LaborHours <= 0m)
        {
            return "This price has no parts and no labor hours.";
        }

        if (entry.LaborHours > 0m && laborRate is null)
        {
            return "The labor rate is not set, so the labor hours can't be priced.";
        }

        // What the calculator makes of this entry alone: each line is rounded to cents, so labor of a hundredth of an hour at a
        // rate of a cent is 0.00, and a part priced 0 is 0. An entry that comes to nothing is not a price, and one too large for a
        // quote cannot be one. Price asks the same, so the detail and the matcher cannot disagree.
        try
        {
            var calculation = QuoteCalculator.CalculateCustom(
                new PriceBook([]),
                QuoteKinds.CarInstall,
                LinesOf(entry, entry.Service),
                0m,
                laborRate);
            return calculation.Total > 0m ? null : "This price comes to $0.00, so it can't be priced.";
        }
        catch (QuoteAmountTooLargeException)
        {
            return "The amounts are too large for a quote.";
        }
    }

    // The entry of the same service whose years touch from..to (inclusive), active or not, other than the one being saved.
    // Every write that can make or move an entry asks this under the site's vehicle-prices lock.
    public static VehiclePriceEntry? FindOverlap(
        IEnumerable<VehiclePriceEntry> entries,
        string service,
        int yearFrom,
        int yearTo,
        Guid? except)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries
            .Where(entry => entry.Id != except && string.Equals(entry.Service, service, StringComparison.Ordinal))
            .Where(entry => entry.YearFrom <= yearTo && yearFrom <= entry.YearTo)
            .OrderBy(entry => entry.YearFrom)
            .ThenBy(entry => entry.Id)
            .FirstOrDefault();
    }
}
