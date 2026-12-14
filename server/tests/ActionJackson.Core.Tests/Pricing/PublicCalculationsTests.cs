using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Pricing;

public class PublicCalculationsTests
{
    private static readonly int Newest = 2027;

    private static VehiclePriceEntry Entry(string service = "car-audio", int from = 2018, int to = 2022, decimal hours = 2.5m) =>
        new(
            Guid.NewGuid(),
            service,
            from,
            to,
            hours,
            true,
            [new VehiclePriceItem(new BuilderItem(Guid.NewGuid(), "HEAD-UNIT", "Head unit", "Parts", "each", 199.99m, CatalogUnitType.PerUnit, true), 1m)]);

    private static Func<string, string, CancellationToken, Task<(IReadOnlyList<VehiclePriceEntry>, decimal?)>> Load(
        List<(string Make, string Model)> calls,
        params VehiclePriceEntry[] entries) =>
        (make, model, _) =>
        {
            calls.Add((make, model));
            return Task.FromResult(((IReadOnlyList<VehiclePriceEntry>)entries, (decimal?)62.5m));
        };

    private static CarCalculateInput Car(string equipment = "we-supply", int year = 2020, string make = "Honda", string model = "Civic") =>
        new(new VehicleInput(year, make, model, null), ["car-audio"], equipment);

    [Fact]
    public void The_lan_check_validates_then_prices_like_the_calculator()
    {
        var book = PriceBooks.Seeded();
        var input = new CalculateInput(new RunsInput(2, null, null, null), null, null, null);

        var outcome = PublicCalculations.Lan(input, SiteOptions.For(Site.Lan), book);

        Assert.Null(outcome.Errors);
        Assert.Null(outcome.Unavailable);
        Assert.Equal(
            CalculationResponse.From(QuoteCalculator.Calculate(book, DropsOnlySelection.From(input.Runs, input.Services, input.Centralization, input.HasExistingPanel))).Total,
            outcome.Answer!.Total);
    }

    [Fact]
    public void The_lan_check_gives_the_validators_errors_and_no_answer_for_a_bad_body()
    {
        var outcome = PublicCalculations.Lan(new CalculateInput(null, null, null, null), SiteOptions.For(Site.Lan), PriceBooks.Seeded());

        Assert.Null(outcome.Answer);
        Assert.Contains("runs", outcome.Errors!.Keys);
    }

    [Fact]
    public void The_lan_check_says_pricing_is_unavailable_when_a_deposit_item_is_missing()
    {
        var book = PriceBooks.Seeded(without: PriceCodes.DepositDrops);

        var outcome = PublicCalculations.Lan(new CalculateInput(new RunsInput(1, null, null, null), null, null, null), SiteOptions.For(Site.Lan), book);

        Assert.Null(outcome.Answer);
        Assert.Null(outcome.Errors);
        Assert.Equal(PriceCodes.DepositDrops, outcome.Unavailable!.Code);
    }

    [Fact]
    public async Task The_car_check_prices_a_listed_vehicle_with_the_keys_of_its_make_and_model()
    {
        var calls = new List<(string, string)>();

        var outcome = await PublicCalculations.CarAsync(Car(make: " Honda ", model: "CIVIC"), Newest, Load(calls, Entry()), CancellationToken.None);

        Assert.Null(outcome.Errors);
        Assert.True(outcome.Answer!.Priced);
        Assert.Equal(356.24m, outcome.Answer.Total);
        Assert.Equal([("honda", "civic")], calls);
    }

    [Theory]
    [InlineData("not-sure")]
    [InlineData("customer-supplies")]
    public async Task Anything_but_we_supply_is_a_request_and_reads_nothing(string equipment)
    {
        var calls = new List<(string, string)>();

        var outcome = await PublicCalculations.CarAsync(Car(equipment), Newest, Load(calls, Entry()), CancellationToken.None);

        Assert.False(outcome.Answer!.Priced);
        Assert.Null(outcome.Answer.Total);
        Assert.Empty(outcome.Answer.Lines);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task A_vehicle_with_no_entry_or_a_year_outside_every_entry_is_a_request()
    {
        var calls = new List<(string, string)>();

        var none = await PublicCalculations.CarAsync(Car(), Newest, Load(calls), CancellationToken.None);
        var gap = await PublicCalculations.CarAsync(Car(year: 2025), Newest, Load(calls, Entry()), CancellationToken.None);

        Assert.False(none.Answer!.Priced);
        Assert.False(gap.Answer!.Priced);
    }

    [Fact]
    public async Task A_make_with_no_letter_or_digit_reads_nothing()
    {
        var calls = new List<(string, string)>();

        var outcome = await PublicCalculations.CarAsync(Car(make: "---"), Newest, Load(calls, Entry()), CancellationToken.None);

        Assert.False(outcome.Answer!.Priced);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task The_car_check_validates_against_the_contract_with_the_callers_newest_year()
    {
        var calls = new List<(string, string)>();

        var future = await PublicCalculations.CarAsync(Car(year: Newest + 1), Newest, Load(calls, Entry()), CancellationToken.None);
        var missing = await PublicCalculations.CarAsync(null, Newest, Load(calls, Entry()), CancellationToken.None);

        Assert.Null(future.Answer);
        Assert.Contains("vehicle.year", future.Errors!.Keys);
        Assert.Contains("vehicle.year", missing.Errors!.Keys);
        Assert.Empty(calls);
    }
}
