using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Pricing;

// What a public calculate endpoint found: exactly one of the answer, the validation errors (a 400 keyed by JSON path) or, for lan,
// the missing catalog item that makes pricing unavailable (a 503).
public sealed record CalculateOutcome<T>(T? Answer, ValidationErrors? Errors, PricingUnavailableException? Unavailable)
    where T : class
{
    public static CalculateOutcome<T> Ok(T answer) => new(answer, null, null);

    public static CalculateOutcome<T> Invalid(ValidationErrors errors) => new(null, errors, null);

    public static CalculateOutcome<T> Unprice(PricingUnavailableException error) => new(null, null, error);
}

// The two public price checks (POST /api/lan/quotes/calculate and POST /api/car/quotes/calculate) after the body is read and the data
// is loaded: validate against the contract, then calculate. The API's endpoints and the edge's offline answers both call these, so a
// body gets the same 400 or the same price from either.
public static class PublicCalculations
{
    // The drops-only part of a lan quote. The public API never sends a discount: the calculator's default is 0.
    public static CalculateOutcome<CalculationResponse> Lan(CalculateInput? input, SiteOptions options, PriceBook book)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(book);
        var errors = CalculateValidator.Validate(input, options, book);
        if (!errors.IsValid)
        {
            return CalculateOutcome<CalculationResponse>.Invalid(errors);
        }

        try
        {
            var selection = DropsOnlySelection.From(input!.Runs, input.Services, input.Centralization, input.HasExistingPanel);
            return CalculateOutcome<CalculationResponse>.Ok(CalculationResponse.From(QuoteCalculator.Calculate(book, selection)));
        }
        catch (PricingUnavailableException e)
        {
            return CalculateOutcome<CalculationResponse>.Unprice(e);
        }
    }

    // A car quote's price check: a price for a listed vehicle, else a request (not priced). `newestYear` is next year by the clock of
    // the caller (BusinessTime.NewestModelYear) and `load` reads the entries of a make and model and the labor rate (CarQuotePricing).
    public static async Task<CalculateOutcome<CarCalculationResponse>> CarAsync(
        CarCalculateInput? input,
        int newestYear,
        Func<string, string, CancellationToken, Task<(IReadOnlyList<VehiclePriceEntry> Entries, decimal? Rate)>> load,
        CancellationToken cancellationToken)
    {
        var errors = CarCalculateValidator.Validate(input, CarOptions.Instance, newestYear);
        if (!errors.IsValid)
        {
            return CalculateOutcome<CarCalculationResponse>.Invalid(errors);
        }

        // Valid: every member the validator requires is present.
        var vehicle = input!.Vehicle!;
        var chosen = input.Services!.Select(service => service!).ToList();
        var result = await CarQuotePricing.PriceAsync(
            vehicle.Year!.Value,
            vehicle.Make!.Trim(),
            vehicle.Model!.Trim(),
            chosen,
            input.Equipment!,
            load,
            cancellationToken);
        return CalculateOutcome<CarCalculationResponse>.Ok(CarCalculationResponse.From(result));
    }
}
