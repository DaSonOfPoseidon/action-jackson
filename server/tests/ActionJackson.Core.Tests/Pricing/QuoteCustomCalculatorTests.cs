using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Tests.Pricing;

public class QuoteCustomCalculatorTests
{
    private static readonly PriceBook Book = PriceBooks.Seeded();

    private static CustomCatalogLine Catalog(decimal price, decimal quantity, string code = "ANY-ITEM") =>
        new(PriceBooks.Entry(code, price), quantity);

    private static CustomQuoteCalculation Calculate(
        IReadOnlyList<CustomLine> lines,
        decimal discount = 0m,
        decimal? laborRate = 50m,
        string kind = QuoteKinds.WholeHome,
        PriceBook? book = null) =>
        QuoteCalculator.CalculateCustom(book ?? Book, kind, lines, discount, laborRate);

    [Fact]
    public void No_lines_is_a_zero_quote_with_the_deposit_of_its_kind()
    {
        var whole = Calculate([], kind: QuoteKinds.WholeHome);
        var drops = Calculate([], kind: QuoteKinds.DropsOnly);

        Assert.Empty(whole.Lines);
        Assert.Equal(0m, whole.Subtotal);
        Assert.Equal(0m, whole.Total);
        Assert.Equal(200m, whole.Deposit);
        Assert.Equal(0m, drops.Total);
        Assert.Equal(0m, drops.Deposit);
    }

    [Fact]
    public void A_catalog_line_is_the_catalog_price_times_the_quantity()
    {
        var item = PriceBooks.Entry("CAM-INSTALL", 85m);

        var result = Calculate([new CustomCatalogLine(item, 3m)]);

        var line = Assert.Single(result.Lines);
        Assert.Equal(item.Id, line.CatalogItemId);
        Assert.Equal(item.Name, line.Description);
        Assert.Equal(3m, line.Quantity);
        Assert.Equal(85m, line.UnitPrice);
        Assert.Equal(255m, line.LineTotal);
        Assert.False(line.IsLabor);
        Assert.Null(line.LaborHours);
        Assert.Equal(255m, result.Subtotal);
        Assert.Equal(255m, result.Total);
    }

    [Fact]
    public void A_media_panel_the_customer_already_has_is_listed_at_no_charge_as_the_public_calculator_lists_it()
    {
        var panel = Book.Require(PriceCodes.MediaPanel);
        var camera = PriceBooks.Entry("CAM-INSTALL", 85m);

        var result = Calculate([new CustomCatalogLine(panel, 1m, ExistingPanel: true), new CustomCatalogLine(camera, 2m)]);

        var line = result.Lines[0];
        Assert.Equal(panel.Id, line.CatalogItemId);
        Assert.Equal(0m, line.UnitPrice);
        Assert.Equal(0m, line.LineTotal);
        Assert.False(line.IsLabor);
        Assert.Equal(170m, result.Subtotal);
        Assert.Equal(170m, result.Total);

        // The public calculator makes the same line (the same words, the same price) from the same rule.
        var selection = new DropsOnlySelection(new Dictionary<string, int>(), 0, 0, "media-panel", HasExistingPanel: true);
        var publicLine = Assert.Single(QuoteCalculator.Calculate(Book, selection).Lines);
        Assert.Equal(publicLine.Description, line.Description);
        Assert.Equal(publicLine.UnitPrice, line.UnitPrice);
        Assert.Equal(publicLine.LineTotal, line.LineTotal);
    }

    [Fact]
    public void An_existing_panel_flag_on_any_item_but_the_media_panel_is_refused()
    {
        var camera = PriceBooks.Entry("CAM-INSTALL", 85m);

        Assert.Throws<ArgumentException>(() => Calculate([new CustomCatalogLine(camera, 1m, ExistingPanel: true)]));
    }

    [Theory]
    [InlineData(PriceCodes.MediaPanel, 0, true)]
    [InlineData(PriceCodes.MediaPanel, 100, false)]
    [InlineData(PriceCodes.PatchPanel, 0, false)]
    [InlineData("CAM-INSTALL", 0, false)]
    public void A_stored_line_is_an_existing_panel_only_for_the_media_panel_at_no_charge(string code, int price, bool existing)
    {
        Assert.Equal(existing, QuoteCalculator.IsExistingPanelLine(code, price));
    }

    [Fact]
    public void A_labor_line_is_the_hours_times_the_rate_with_no_catalog_item()
    {
        var result = Calculate([new CustomLaborLine("Site survey", 2.5m)], laborRate: 47.33m);

        var line = Assert.Single(result.Lines);
        Assert.Null(line.CatalogItemId);
        Assert.Equal("Site survey", line.Description);
        Assert.Equal(2.5m, line.Quantity);
        Assert.Equal(2.5m, line.LaborHours);
        Assert.Equal(47.33m, line.UnitPrice);
        Assert.True(line.IsLabor);
        Assert.Equal(118.33m, line.LineTotal);
    }

    [Fact]
    public void A_labor_line_is_rounded_once_away_from_zero()
    {
        // 1.25 h x 47.33 = 59.1625, which is 59.16.
        var result = Calculate([new CustomLaborLine("Run cable", 1.25m)], laborRate: 47.33m);

        Assert.Equal(59.16m, result.Lines[0].LineTotal);
        Assert.Equal(59.16m, result.Subtotal);
    }

    [Fact]
    public void A_catalog_line_midpoint_rounds_away_from_zero()
    {
        // 0.5 x 0.05 = 0.025, which is 0.03 (banker's rounding would give 0.02).
        var result = Calculate([Catalog(0.05m, 0.5m)]);

        Assert.Equal(0.03m, result.Lines[0].LineTotal);
        Assert.Equal(0.03m, result.Total);
    }

    [Fact]
    public void The_subtotal_is_the_exact_sum_of_the_rounded_line_totals()
    {
        // Each line is 0.025 rounded to 0.03; three of them are 0.09, not round(0.075) = 0.08.
        var result = Calculate([Catalog(0.05m, 0.5m), Catalog(0.05m, 0.5m), Catalog(0.05m, 0.5m)]);

        Assert.Equal(0.09m, result.Subtotal);
        Assert.Equal(0.09m, result.Total);
    }

    [Fact]
    public void The_discount_is_taken_off_the_subtotal_and_rounded_once_away_from_zero()
    {
        // 10.05 at 50% is 5.025, which is 5.03.
        var result = Calculate([Catalog(10.05m, 1m)], discount: 50m);

        Assert.Equal(10.05m, result.Subtotal);
        Assert.Equal(50m, result.DiscountPercent);
        Assert.Equal(5.03m, result.Total);
    }

    [Theory]
    [InlineData(0, 300)]
    [InlineData(100, 0)]
    [InlineData(12.5, 262.5)]
    public void The_discount_bounds_and_a_fraction_are_accepted(double discount, double expectedTotal)
    {
        var result = Calculate([Catalog(100m, 3m)], (decimal)discount);

        Assert.Equal((decimal)expectedTotal, result.Total);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    public void A_discount_outside_0_to_100_throws(double discount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([Catalog(100m, 1m)], (decimal)discount));
    }

    [Fact]
    public void Lines_keep_their_order()
    {
        var result = Calculate([new CustomLaborLine("B", 1m), Catalog(10m, 1m), new CustomLaborLine("A", 1m)]);

        Assert.Equal(["B", "ANY-ITEM item", "A"], result.Lines.Select(line => line.Description));
    }

    [Theory]
    [InlineData("100.00", false)]
    [InlineData("100.01", true)]
    [InlineData("99.99", false)]
    public void A_drops_deposit_is_owed_only_over_the_threshold(string total, bool owed)
    {
        var amount = decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture);

        var result = Calculate([Catalog(amount, 1m)], kind: QuoteKinds.DropsOnly);

        Assert.Equal(owed ? 20m : 0m, result.Deposit);
    }

    [Fact]
    public void A_drops_deposit_follows_the_discounted_total()
    {
        // 150 is over the threshold; at 50% off it is 75, which is not.
        var result = Calculate([Catalog(150m, 1m)], discount: 50m, kind: QuoteKinds.DropsOnly);

        Assert.Equal(75m, result.Total);
        Assert.Equal(0m, result.Deposit);
    }

    [Fact]
    public void A_whole_home_deposit_is_the_whole_home_price_whatever_the_total()
    {
        var result = Calculate([Catalog(5000m, 1m)], kind: QuoteKinds.WholeHome);

        Assert.Equal(5000m, result.Total);
        Assert.Equal(200m, result.Deposit);
    }

    [Fact]
    public void A_car_quote_owes_no_deposit_and_needs_no_deposit_item()
    {
        var empty = new PriceBook([]);

        var none = Calculate([], kind: QuoteKinds.CarInstall, book: empty);
        var priced = Calculate([new CustomLaborLine("Install", 2m), Catalog(300m, 1m)], kind: QuoteKinds.CarInstall, book: empty);

        Assert.Equal(0m, none.Deposit);
        Assert.Equal(0m, none.Total);
        Assert.Equal(400m, priced.Total);
        Assert.Equal(0m, priced.Deposit);
    }

    [Fact]
    public void A_missing_deposit_item_is_unavailable_never_zero()
    {
        var withoutWhole = PriceBooks.Seeded(change: null, PriceCodes.DepositWhole);
        var withoutDrops = PriceBooks.Seeded(change: null, PriceCodes.DepositDrops);

        Assert.Equal(
            PriceCodes.DepositWhole,
            Assert.Throws<PricingUnavailableException>(() => Calculate([], kind: QuoteKinds.WholeHome, book: withoutWhole)).Code);
        Assert.Equal(
            PriceCodes.DepositDrops,
            Assert.Throws<PricingUnavailableException>(() => Calculate([], kind: QuoteKinds.DropsOnly, book: withoutDrops)).Code);
    }

    [Fact]
    public void An_unknown_kind_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Calculate([], kind: "mystery"));
    }

    [Fact]
    public void A_labor_line_without_a_rate_throws()
    {
        Assert.Throws<InvalidOperationException>(() => Calculate([new CustomLaborLine("Survey", 1m)], laborRate: null));
    }

    [Fact]
    public void The_extreme_quantities_are_exact()
    {
        var small = Calculate([Catalog(10m, 0.01m)]);
        var large = Calculate([Catalog(10m, 9999.99m)]);

        Assert.Equal(0.10m, small.Total);
        Assert.Equal(99999.90m, large.Total);
    }

    [Fact]
    public void A_line_that_does_not_fit_a_numeric_12_2_column_throws()
    {
        Assert.Throws<QuoteAmountTooLargeException>(() => Calculate([Catalog(Money.Max, 2m)]));
    }

    [Fact]
    public void A_subtotal_that_does_not_fit_throws_even_when_each_line_does()
    {
        Assert.Throws<QuoteAmountTooLargeException>(() => Calculate([Catalog(Money.Max, 1m), Catalog(0.01m, 1m)]));
    }

    [Fact]
    public void The_largest_amount_that_fits_is_accepted()
    {
        var result = Calculate([Catalog(Money.Max, 1m)]);

        Assert.Equal(Money.Max, result.Total);
    }

    private static CustomEquipmentLine Equipment(decimal cost, decimal quantity = 1m, string description = "Camera kit") =>
        new(description, quantity, cost);

    [Theory]
    [InlineData("400", 1, "440.00", "440.00", "40.00")]
    [InlineData("100", 4, "110.00", "440.00", "40.00")]
    [InlineData("0.05", 1, "0.06", "0.06", "0.01")]
    [InlineData("33.33", 3, "36.66", "109.98", "9.99")]
    [InlineData("0.01", 1, "0.01", "0.01", "0.00")]
    public void An_equipment_line_has_its_fee_inside_one_unit_price_rounded_once(
        string cost, int quantity, string unitPrice, string lineTotal, string fee)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        var result = Calculate([Equipment(decimal.Parse(cost, inv), quantity)]);

        var line = Assert.Single(result.Lines);
        Assert.Null(line.CatalogItemId);
        Assert.Equal("Camera kit", line.Description);
        Assert.Equal(quantity, line.Quantity);
        Assert.Equal(decimal.Parse(unitPrice, inv), line.UnitPrice);
        Assert.Equal(decimal.Parse(lineTotal, inv), line.LineTotal);
        Assert.Equal(decimal.Parse(cost, inv), line.UnitCost);
        Assert.False(line.IsLabor);
        Assert.Null(line.LaborHours);

        // What the customer sees multiplies out exactly, and the fee is what is left over the cost.
        Assert.Equal(line.Quantity * line.UnitPrice, line.LineTotal);
        Assert.Equal(decimal.Parse(fee, inv), QuoteCalculator.EquipmentFee(line));
        Assert.Equal(decimal.Parse(lineTotal, inv), result.Subtotal);
    }

    [Fact]
    public void The_fee_percent_is_ten()
    {
        Assert.Equal(10m, QuoteCalculator.EquipmentFeePercent);
    }

    [Fact]
    public void Only_an_equipment_line_has_a_cost_and_a_fee()
    {
        var result = Calculate([Catalog(10m, 1m), new CustomLaborLine("Survey", 1m), Equipment(10m)]);

        Assert.Null(result.Lines[0].UnitCost);
        Assert.Null(result.Lines[1].UnitCost);
        Assert.Null(QuoteCalculator.EquipmentFee(result.Lines[0]));
        Assert.Null(QuoteCalculator.EquipmentFee(result.Lines[1]));
        Assert.Equal(10m, result.Lines[2].UnitCost);
        Assert.Equal(1m, QuoteCalculator.EquipmentFee(result.Lines[2]));
    }

    [Fact]
    public void Equipment_prices_without_a_labor_rate()
    {
        var result = Calculate([Equipment(400m)], laborRate: null);

        Assert.Equal(440m, result.Total);
    }

    [Fact]
    public void Equipment_works_with_catalog_and_labor_lines_and_the_discount_takes_the_whole_subtotal()
    {
        // 255 + 100 (2 h at 50) + 440 = 795; 10% off is 715.50.
        var result = Calculate(
            [Catalog(85m, 3m), new CustomLaborLine("Survey", 2m), Equipment(400m)],
            discount: 10m);

        Assert.Equal(795m, result.Subtotal);
        Assert.Equal(715.50m, result.Total);
    }

    [Fact]
    public void Equipment_alone_can_cross_the_drops_deposit_threshold()
    {
        // 90 of catalog is under the 100 threshold; the equipment (440) takes it over.
        var under = Calculate([Catalog(90m, 1m)], kind: QuoteKinds.DropsOnly);
        var over = Calculate([Catalog(90m, 1m), Equipment(10m)], kind: QuoteKinds.DropsOnly);

        Assert.Equal(0m, under.Deposit);
        Assert.Equal(20m, over.Deposit);
    }

    [Fact]
    public void Equipment_midpoint_rounds_away_from_zero()
    {
        // 0.15 x 1.1 = 0.165, which is 0.17 (banker's rounding would give 0.16).
        var result = Calculate([Equipment(0.15m)]);

        Assert.Equal(0.17m, result.Lines[0].UnitPrice);
    }

    [Fact]
    public void Equipment_that_is_over_the_maximum_once_the_fee_is_in_throws()
    {
        Assert.Throws<QuoteAmountTooLargeException>(() => Calculate([Equipment(Money.Max)]));
        Assert.Throws<QuoteAmountTooLargeException>(() => Calculate([Equipment(Money.Max / 2m, 9999m)]));
    }

    [Fact]
    public void Equipment_that_fits_with_its_fee_is_accepted()
    {
        // 9_090_909_090.90 x 1.1 = 9_999_999_999.99.
        var result = Calculate([Equipment(9_090_909_090.90m)]);

        Assert.Equal(Money.Max, result.Total);
    }
}
