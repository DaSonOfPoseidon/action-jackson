using System.Text.Json.Serialization;

namespace ActionJackson.Core.Pricing;

// What the public price endpoints answer, in Core so the API and the edge's offline answers are one copy and one JSON shape. No
// internal id leaves: a line has the catalog code, never the catalog row's id.

// A line of a car price: no code (a labor line has no catalog item) and no id.
public sealed record CarCalculatedLineResponse(string Description, decimal Quantity, decimal UnitPrice, decimal LineTotal);

// The answer of the car quote's price check. Not priced: no lines and no amounts (null, never 0, so no page can show a made-up
// price), and the admin prices the request by hand.
public sealed record CarCalculationResponse(
    bool Priced,
    IReadOnlyList<CarCalculatedLineResponse> Lines,
    decimal? Subtotal,
    decimal? Total,
    decimal Deposit)
{
    public static CarCalculationResponse From(VehiclePriceResult result) =>
        result.Calculation is { } calculation && result.Priced
            ? new CarCalculationResponse(
                true,
                [.. calculation.Lines.Select(line => new CarCalculatedLineResponse(line.Description, line.Quantity, line.UnitPrice, line.LineTotal))],
                calculation.Subtotal,
                calculation.Total,
                calculation.Deposit)
            : new CarCalculationResponse(false, [], null, null, 0m);
}

public sealed record CalculatedLineResponse(string Code, string Description, int Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record CalculationResponse(
    IReadOnlyList<CalculatedLineResponse> Lines,
    decimal Subtotal,
    decimal Total,
    decimal Deposit)
{
    public static CalculationResponse From(QuoteCalculation calculation) =>
        new(
            [.. calculation.Lines.Select(line => new CalculatedLineResponse(line.Code, line.Description, line.Quantity, line.UnitPrice, line.LineTotal))],
            calculation.Subtotal,
            calculation.Total,
            calculation.Deposit);
}

public sealed record DropsOnlyDeposit(decimal DepositThreshold, decimal DepositAmount);

public sealed record WholeHomeDeposit(decimal DepositAmount);

// The unit prices of the active catalog items the calculator uses, and the limits of the form's fields.
// An option whose item is missing or inactive is left out, so the form cannot offer what cannot be priced.
public sealed record PricingResponse(
    IReadOnlyDictionary<string, decimal> Runs,
    IReadOnlyDictionary<string, decimal> Services,
    IReadOnlyDictionary<string, decimal> Centralization,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DropsOnlyDeposit? DropsOnly,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WholeHomeDeposit? WholeHome,
    OptionLimits Limits)
{
    public static PricingResponse From(PriceBook book, SiteOptions options)
    {
        var runs = new Dictionary<string, decimal>();
        foreach (var runType in options.Quote.RunTypes)
        {
            if (book.Find(PriceCodes.RunCode(runType.Value)) is { } item)
            {
                runs[runType.Value] = item.Price;
            }
        }

        var services = new Dictionary<string, decimal>();
        if (book.Find(PriceCodes.ApMount) is { } apMount)
        {
            services["apMounts"] = apMount.Price;
        }

        if (book.Find(PriceCodes.EthernetRelocation) is { } relocation)
        {
            services["ethernetRelocations"] = relocation.Price;
        }

        var centralization = new Dictionary<string, decimal>();
        foreach (var option in options.Quote.Centralization)
        {
            if (book.Find(PriceCodes.CentralizationCode(option.Value)) is { } item)
            {
                centralization[option.Value] = item.Price;
            }
        }

        return new PricingResponse(
            runs,
            services,
            centralization,
            book.DropsDeposit is { } drops ? new DropsOnlyDeposit(drops.Threshold, drops.Amount) : null,
            book.WholeHomeDeposit is { } whole ? new WholeHomeDeposit(whole.Price) : null,
            options.Limits);
    }
}
