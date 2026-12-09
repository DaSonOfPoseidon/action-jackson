using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Pricing;

public class VehiclePricingTests
{
    private static readonly IReadOnlyList<Option> Services = CarOptions.Instance.Quote.Services;

    private static BuilderItem Item(string code, decimal price, bool active = true, CatalogUnitType unit = CatalogUnitType.PerUnit) =>
        new(Guid.NewGuid(), code, $"{code} name", "Parts", "each", price, unit, active);

    private static VehiclePriceEntry Entry(
        string service,
        int from = 2018,
        int to = 2022,
        decimal hours = 0m,
        bool active = true,
        params VehiclePriceItem[] parts) =>
        new(Guid.NewGuid(), service, from, to, hours, active, parts);

    private static VehiclePriceItem Part(BuilderItem item, decimal quantity = 1m) => new(item, quantity);

    private static VehiclePriceResult Price(
        IReadOnlyList<VehiclePriceEntry> entries,
        int year = 2020,
        string[]? services = null,
        string equipment = "we-supply",
        decimal? rate = 50m) =>
        VehiclePricing.Price(year, services ?? ["car-audio"], equipment, entries, Services, rate);

    [Fact]
    public void A_listed_vehicle_with_parts_and_labor_is_priced_through_the_custom_calculator()
    {
        var head = Item("HEAD-UNIT", 199.99m);
        var harness = Item("HARNESS", 12.5m);
        var entry = Entry("car-audio", hours: 2.5m, parts: [Part(head), Part(harness, 2m)]);

        var result = Price([entry]);

        Assert.True(result.Priced);
        var calculation = result.Calculation!;

        // Parts by catalog code, then the labor line.
        Assert.Collection(
            calculation.Lines,
            line =>
            {
                Assert.Equal(harness.Id, line.CatalogItemId);
                Assert.Equal(25m, line.LineTotal);
            },
            line => Assert.Equal(head.Id, line.CatalogItemId),
            line =>
            {
                Assert.True(line.IsLabor);
                Assert.Equal("Labor: Car audio", line.Description);
                Assert.Equal(2.5m, line.LaborHours);
                Assert.Equal(125m, line.LineTotal);
            });
        Assert.Equal(349.99m, calculation.Subtotal);
        Assert.Equal(349.99m, calculation.Total);
        Assert.Equal(0m, calculation.Deposit);

        var direct = QuoteCalculator.CalculateCustom(
            new PriceBook([]),
            QuoteKinds.CarInstall,
            [new CustomCatalogLine(harness.ToEntry(), 2m), new CustomCatalogLine(head.ToEntry(), 1m), new CustomLaborLine("Labor: Car audio", 2.5m)],
            0m,
            50m);
        Assert.Equal(direct.Subtotal, calculation.Subtotal);
        Assert.Equal(direct.Total, calculation.Total);
    }

    [Fact]
    public void Lines_follow_the_order_of_the_contracts_services_not_the_order_chosen()
    {
        var audio = Item("AUDIO-PART", 10m);
        var remote = Item("REMOTE-PART", 20m);
        var entries = new[] { Entry("remote-start", parts: [Part(remote)]), Entry("car-audio", parts: [Part(audio)]) };

        var result = Price(entries, services: ["remote-start", "car-audio"]);

        Assert.True(result.Priced);
        Assert.Equal([audio.Id, remote.Id], result.Calculation!.Lines.Select(line => line.CatalogItemId));
    }

    [Fact]
    public void The_year_range_is_inclusive_at_both_ends()
    {
        var entry = Entry("car-audio", 2018, 2022, parts: [Part(Item("A", 10m))]);

        Assert.True(Price([entry], year: 2018).Priced);
        Assert.True(Price([entry], year: 2022).Priced);
        Assert.False(Price([entry], year: 2017).Priced);
        Assert.False(Price([entry], year: 2023).Priced);
    }

    [Fact]
    public void Customer_supplied_or_unsure_equipment_is_a_request()
    {
        var entry = Entry("car-audio", parts: [Part(Item("A", 10m))]);

        Assert.False(Price([entry], equipment: "customer-supplies").Priced);
        Assert.False(Price([entry], equipment: "not-sure").Priced);
        Assert.False(Price([entry], equipment: "").Priced);
    }

    [Fact]
    public void One_service_without_an_entry_makes_the_whole_quote_a_request_never_a_partial_price()
    {
        var entry = Entry("car-audio", parts: [Part(Item("A", 10m))]);

        var result = Price([entry], services: ["car-audio", "remote-start"]);

        Assert.False(result.Priced);
        Assert.Null(result.Calculation);
    }

    [Fact]
    public void An_inactive_entry_is_ignored()
    {
        var entry = Entry("car-audio", active: false, parts: [Part(Item("A", 10m))]);

        Assert.False(Price([entry]).Priced);
    }

    [Fact]
    public void An_inactive_or_unlineable_part_makes_a_request()
    {
        Assert.False(Price([Entry("car-audio", parts: [Part(Item("A", 10m, active: false))])]).Priced);
        Assert.False(Price([Entry("car-audio", parts: [Part(Item("DEPOSIT-X", 10m))])]).Priced);
        Assert.False(Price([Entry("car-audio", parts: [Part(Item("T", 10m, unit: CatalogUnitType.Threshold))])]).Priced);
    }

    [Fact]
    public void Labor_with_no_usable_rate_is_a_request_but_parts_alone_need_no_rate()
    {
        var withLabor = Entry("car-audio", hours: 1m, parts: [Part(Item("A", 10m))]);
        var partsOnly = Entry("car-audio", parts: [Part(Item("A", 10m))]);

        Assert.False(Price([withLabor], rate: null).Priced);
        Assert.True(Price([partsOnly], rate: null).Priced);
        Assert.True(Price([withLabor], rate: 50m).Priced);
    }

    [Fact]
    public void Labor_only_is_priced()
    {
        var result = Price([Entry("security", hours: 3m)], services: ["security"], rate: 40m);

        Assert.True(result.Priced);
        Assert.Equal(120m, result.Calculation!.Total);
        Assert.Equal("Labor: Security and dash cams", Assert.Single(result.Calculation.Lines).Description);
    }

    [Fact]
    public void An_entry_with_nothing_to_charge_or_a_free_total_is_not_priced()
    {
        Assert.False(Price([Entry("car-audio")]).Priced);
        Assert.False(Price([Entry("car-audio", parts: [Part(Item("FREE", 0m))])]).Priced);
    }

    [Fact]
    public void An_entry_that_rounds_to_nothing_is_a_problem_and_never_priced()
    {
        // 0.01 hours at a rate of 0.01 is 0.0001, which rounds to 0.00: labor that costs nothing is not a price.
        var tiny = Entry("security", hours: 0.01m);
        var free = Entry("car-audio", parts: [Part(Item("FREE", 0m))]);

        Assert.NotNull(VehiclePricing.Problem(tiny, 0.01m));
        Assert.NotNull(VehiclePricing.Problem(free, 50m));
        Assert.False(Price([tiny], services: ["security"], rate: 0.01m).Priced);

        // The decision is the one copy: an entry the detail calls priceable is priced, and one it does not is a request, even next
        // to an entry that would price on its own.
        var paid = Entry("car-audio", parts: [Part(Item("A", 10m))]);
        Assert.False(Price([tiny, paid], services: ["security", "car-audio"], rate: 0.01m).Priced);
        Assert.Null(VehiclePricing.Problem(paid, 0.01m));
        Assert.True(Price([paid], rate: 0.01m).Priced);
    }

    [Fact]
    public void Two_active_entries_that_hold_the_year_are_ambiguous_and_make_a_request()
    {
        var a = Entry("car-audio", 2018, 2022, parts: [Part(Item("A", 10m))]);
        var b = Entry("car-audio", 2020, 2024, parts: [Part(Item("B", 10m))]);

        Assert.False(Price([a, b], year: 2021).Priced);
        Assert.True(Price([a, b], year: 2018).Priced);
    }

    [Fact]
    public void An_unknown_service_or_none_chosen_is_a_request()
    {
        var entry = Entry("car-audio", parts: [Part(Item("A", 10m))]);

        Assert.False(Price([entry], services: ["flux-capacitor"]).Priced);
        Assert.False(Price([entry], services: []).Priced);
    }

    [Fact]
    public void An_amount_too_large_for_a_quote_is_a_request_not_an_error()
    {
        // Each line fits numeric(12,2); their sum does not.
        var entry = Entry("car-audio", parts: [Part(Item("BIG-1", 1_000_000m), 9999.99m), Part(Item("BIG-2", 1_000_000m), 9999.99m)]);

        Assert.False(Price([entry]).Priced);
    }

    [Fact]
    public void The_money_is_rounded_once_per_line_away_from_zero()
    {
        var entry = Entry("car-audio", hours: 0.01m, parts: [Part(Item("A", 0.01m), 0.5m)]);

        var result = Price([entry], rate: 50m);

        // 0.5 x 0.01 = 0.005 -> 0.01 and 0.01 x 50 = 0.50.
        Assert.Equal(0.51m, result.Calculation!.Total);
    }

    [Fact]
    public void Problem_names_why_an_entry_would_not_price()
    {
        var part = Item("A", 10m);

        Assert.Null(VehiclePricing.Problem(Entry("car-audio", hours: 1m, parts: [Part(part)]), 50m));
        Assert.NotNull(VehiclePricing.Problem(Entry("car-audio", active: false, parts: [Part(part)]), 50m));
        Assert.Contains("A", VehiclePricing.Problem(Entry("car-audio", parts: [Part(Item("A", 1m, active: false))]), 50m));
        Assert.Contains("labor rate", VehiclePricing.Problem(Entry("car-audio", hours: 1m, parts: [Part(part)]), null));
        Assert.NotNull(VehiclePricing.Problem(Entry("car-audio"), 50m));
    }

    [Fact]
    public void FindOverlap_is_inclusive_per_service_and_ignores_the_entry_being_saved()
    {
        var existing = Entry("car-audio", 2018, 2022, parts: [Part(Item("A", 1m))]);
        var other = Entry("remote-start", 2018, 2022, parts: [Part(Item("B", 1m))]);
        var entries = new[] { existing, other };

        Assert.Same(existing, VehiclePricing.FindOverlap(entries, "car-audio", 2022, 2025, null));
        Assert.Same(existing, VehiclePricing.FindOverlap(entries, "car-audio", 2010, 2018, null));
        Assert.Same(existing, VehiclePricing.FindOverlap(entries, "car-audio", 2019, 2020, null));
        Assert.Null(VehiclePricing.FindOverlap(entries, "car-audio", 2023, 2025, null));
        Assert.Null(VehiclePricing.FindOverlap(entries, "car-audio", 2010, 2017, null));
        Assert.Null(VehiclePricing.FindOverlap(entries, "security", 2018, 2022, null));
        Assert.Null(VehiclePricing.FindOverlap(entries, "car-audio", 2018, 2022, existing.Id));
    }

    [Fact]
    public void An_entry_is_named_with_its_years_vehicle_and_service()
    {
        Assert.Equal("2018–2022 Honda Civic (Car audio)", VehiclePricing.Describe(2018, 2022, "Honda", "Civic", "Car audio"));
        Assert.Equal("2020 Honda Civic (Car audio)", VehiclePricing.Describe(2020, 2020, "Honda", "Civic", "Car audio"));
    }

    [Fact]
    public void FindOverlap_counts_an_inactive_entry()
    {
        var off = Entry("car-audio", 2018, 2022, active: false, parts: [Part(Item("A", 1m))]);

        Assert.Same(off, VehiclePricing.FindOverlap([off], "car-audio", 2020, 2020, null));
    }
}
