using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class QuoteAdminValidatorTests
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 15, 30, 12, TimeSpan.Zero);

    // ---- the list query ----

    private static ValidationErrors List(
        out QuoteListQuery? query,
        string? site = null,
        string? status = null,
        string? q = null,
        string? limit = null,
        string? before = null) =>
        QuoteListQueryValidator.Validate(site, status, q, limit, before, out query);

    [Fact]
    public void An_empty_query_lists_everything_with_the_default_limit()
    {
        var errors = List(out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(new QuoteListQuery(null, null, null, 50, null), query);
    }

    [Fact]
    public void Every_parameter_is_read()
    {
        var cursor = new QuoteCursor(Moment, Site.Car, "12345678");

        var errors = List(out var query, "car", "Reviewed", "  jane ", "7", cursor.Encode());

        Assert.True(errors.IsValid);
        Assert.Equal(new QuoteListQuery(Site.Car, QuoteStatus.Reviewed, "jane", 7, cursor), query);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("LAN")]
    [InlineData("lan,car")]
    public void An_unknown_site_is_refused(string site)
    {
        Assert.Equal(["site"], List(out _, site: site).Keys);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("PENDING")]
    [InlineData("0")]
    [InlineData("New")]
    [InlineData("Pending,Approved")]
    public void An_unknown_or_miscased_status_is_refused(string status)
    {
        Assert.Equal(["status"], List(out _, status: status).Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("many")]
    [InlineData("+5")]
    public void A_limit_outside_1_to_100_is_refused(string limit)
    {
        Assert.Equal(["limit"], List(out _, limit: limit).Keys);
    }

    [Theory]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void A_search_with_control_characters_is_refused(string q)
    {
        Assert.Equal(["q"], List(out _, q: q).Keys);
    }

    [Fact]
    public void A_search_of_100_characters_is_allowed_and_101_is_not()
    {
        Assert.True(List(out _, q: new string('a', 100)).IsValid);
        Assert.Equal(["q"], List(out _, q: new string('a', 101)).Keys);
    }

    [Theory]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    public void A_bad_cursor_is_refused(string before)
    {
        Assert.Equal(["before"], List(out _, before: before).Keys);
    }

    [Fact]
    public void A_quote_cursor_round_trips_and_has_the_wire_format_of_the_consultation_cursor()
    {
        var quote = new QuoteCursor(Moment.AddTicks(7), Site.Lan, "00000042");
        var consultation = new ConsultationCursor(Moment.AddTicks(7), Site.Lan, "00000042");

        Assert.True(QuoteCursor.TryDecode(quote.Encode(), out var back));
        Assert.Equal(quote, back);
        Assert.Equal(consultation.Encode(), quote.Encode());
    }

    [Theory]
    [InlineData("1.lan.1234567")]
    [InlineData("1.main.12345678")]
    [InlineData("x.lan.12345678")]
    [InlineData("1.lan.12345678.extra")]
    public void A_well_encoded_but_wrong_cursor_is_refused(string payload)
    {
        var text = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.False(QuoteCursor.TryDecode(text, out _));
    }

    // ---- the patch ----

    private static ValidationErrors Patch(
        out QuotePatch? patch,
        string? status = "Reviewed",
        string? expected = "Pending",
        bool withVersion = true) =>
        QuotePatchValidator.Validate(new QuotePatchInput(status, expected, withVersion ? Moment : null), out patch);

    [Fact]
    public void A_status_move_is_read()
    {
        var errors = Patch(out var patch);

        Assert.True(errors.IsValid);
        Assert.Equal(new QuotePatch(QuoteStatus.Pending, QuoteStatus.Reviewed, Moment), patch);
    }

    [Fact]
    public void The_version_the_admin_saw_is_required()
    {
        Assert.Equal(["expectedUpdatedAt"], Patch(out var patch, withVersion: false).Keys);
        Assert.Null(patch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pending")]
    [InlineData("2")]
    public void The_expected_status_is_required_and_exact(string? expected)
    {
        Assert.Equal(["expectedStatus"], Patch(out _, expected: expected).Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("reviewed")]
    [InlineData("Reviewed ")]
    [InlineData("New")]
    public void The_status_is_required_and_exact(string? status)
    {
        Assert.Equal(["status"], Patch(out _, status: status).Keys);
    }

    // ---- the lines ----

    private static readonly Guid CameraId = Guid.NewGuid();
    private static readonly Guid InactiveId = Guid.NewGuid();
    private static readonly Guid ThresholdId = Guid.NewGuid();
    private static readonly Guid DepositId = Guid.NewGuid();
    private static readonly Guid PanelId = Guid.NewGuid();

    private static readonly Dictionary<Guid, BuilderItem> Catalog = new()
    {
        [CameraId] = Item(CameraId, "CAM-INSTALL", 85m),
        [InactiveId] = Item(InactiveId, "OLD-ITEM", 10m, isActive: false),
        [ThresholdId] = Item(ThresholdId, "SOME-THRESHOLD", 10m, CatalogUnitType.Threshold),
        [DepositId] = Item(DepositId, PriceCodes.DepositWhole, 200m, CatalogUnitType.FlatFee),
        [PanelId] = Item(PanelId, PriceCodes.MediaPanel, 100m),
    };

    private static BuilderItem Item(Guid id, string code, decimal price, CatalogUnitType unit = CatalogUnitType.PerUnit, bool isActive = true) =>
        new(id, code, $"{code} item", "Category", "each", price, unit, isActive);

    private static QuoteLineInput Cat(string? id, decimal? quantity) => new(id, quantity, null);

    private static QuoteLineInput Labor(string? description, decimal? hours) => new(null, null, new QuoteLaborInput(description, hours));

    private static ValidationErrors Lines(
        out QuoteLinesRequest? request,
        List<QuoteLineInput?>? lines,
        decimal? discount = 0m,
        decimal? laborRate = 50m,
        string? expectedStatus = "Pending",
        bool withVersion = true,
        bool requireVersion = true,
        bool allowEquipment = true) =>
        QuoteLinesValidator.Validate(
            new QuoteLinesInput(expectedStatus, withVersion ? Moment : null, discount, lines),
            Catalog,
            laborRate,
            requireVersion,
            allowEquipment,
            out request);

    private static QuoteLineInput Equipment(string? description, decimal? quantity, decimal? unitCost) =>
        new(null, null, null, Equipment: new QuoteEquipmentInput(description, quantity, unitCost));

    [Fact]
    public void A_catalog_line_and_a_labor_line_are_read_in_order()
    {
        var errors = Lines(out var request, [Cat(CameraId.ToString(), 2m), Labor("  Run the cable  ", 1.5m)], discount: 12.5m);

        Assert.True(errors.IsValid);
        Assert.Equal(QuoteStatus.Pending, request!.ExpectedStatus);
        Assert.Equal(Moment, request.ExpectedUpdatedAt);
        Assert.Equal(12.5m, request.DiscountPercent);
        var catalog = Assert.IsType<CustomCatalogLine>(request.Lines[0]);
        Assert.Equal(CameraId, catalog.Item.Id);
        Assert.Equal(85m, catalog.Item.Price);
        Assert.Equal(2m, catalog.Quantity);
        Assert.Equal(new CustomLaborLine("Run the cable", 1.5m), request.Lines[1]);
    }

    [Fact]
    public void A_media_panel_line_may_be_marked_as_one_the_customer_already_has()
    {
        var errors = Lines(out var request, [new QuoteLineInput(PanelId.ToString(), 1m, null, ExistingPanel: true), new QuoteLineInput(PanelId.ToString(), 1m, null, ExistingPanel: false), Cat(PanelId.ToString(), 1m)]);

        Assert.True(errors.IsValid);
        Assert.True(Assert.IsType<CustomCatalogLine>(request!.Lines[0]).ExistingPanel);
        Assert.False(Assert.IsType<CustomCatalogLine>(request.Lines[1]).ExistingPanel);
        Assert.False(Assert.IsType<CustomCatalogLine>(request.Lines[2]).ExistingPanel);
    }

    [Fact]
    public void The_existing_panel_flag_on_another_item_or_on_labor_is_refused_on_that_line()
    {
        var camera = new QuoteLineInput(CameraId.ToString(), 1m, null, ExistingPanel: true);
        var labor = new QuoteLineInput(null, null, new QuoteLaborInput("Survey", 1m), ExistingPanel: true);
        var falseOnLabor = new QuoteLineInput(null, null, new QuoteLaborInput("Survey", 1m), ExistingPanel: false);

        var errors = Lines(out _, [camera, labor, falseOnLabor]);

        Assert.Equal(["lines[0].existingPanel", "lines[1].existingPanel"], errors.Keys.Order());
    }

    [Fact]
    public void No_lines_is_allowed()
    {
        var errors = Lines(out var request, []);

        Assert.True(errors.IsValid);
        Assert.Empty(request!.Lines);
    }

    [Fact]
    public void Lines_are_required()
    {
        Assert.Equal(["lines"], Lines(out _, null).Keys);
    }

    [Fact]
    public void A_hundred_lines_are_allowed_and_a_hundred_and_one_are_not()
    {
        List<QuoteLineInput?> Many(int count) => [.. Enumerable.Range(0, count).Select(_ => Cat(CameraId.ToString(), 1m))];

        Assert.True(Lines(out _, Many(100)).IsValid);
        Assert.Equal(["lines"], Lines(out _, Many(101)).Keys);
    }

    [Fact]
    public void A_null_line_is_refused_under_its_path()
    {
        Assert.Equal(["lines[1]"], Lines(out _, [Cat(CameraId.ToString(), 1m), null]).Keys);
    }

    [Fact]
    public void A_line_with_both_kinds_or_neither_is_refused()
    {
        var both = new QuoteLineInput(CameraId.ToString(), 1m, new QuoteLaborInput("x", 1m));
        var neither = new QuoteLineInput(null, null, null);

        Assert.Equal(["lines[0]", "lines[1]"], Lines(out _, [both, neither]).Keys.Order());
    }

    [Theory]
    [InlineData("0.01", true)]
    [InlineData("9999.99", true)]
    [InlineData("10000", false)]
    [InlineData("9999.991", false)]
    [InlineData("1.234", false)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("0.001", false)]
    public void A_quantity_is_over_zero_at_most_9999_99_with_two_decimals(string text, bool valid)
    {
        var quantity = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var errors = Lines(out _, [Cat(CameraId.ToString(), quantity)]);

        Assert.Equal(valid, errors.IsValid);
        if (!valid)
        {
            Assert.Equal(["lines[0].quantity"], errors.Keys);
        }
    }

    [Theory]
    [InlineData("0.01", true)]
    [InlineData("9999.99", true)]
    [InlineData("10000", false)]
    [InlineData("1.255", false)]
    [InlineData("0", false)]
    [InlineData("-0.5", false)]
    public void Hours_follow_the_same_rule(string text, bool valid)
    {
        var hours = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var errors = Lines(out _, [Labor("Survey", hours)]);

        Assert.Equal(valid, errors.IsValid);
        if (!valid)
        {
            Assert.Equal(["lines[0].labor.hours"], errors.Keys);
        }
    }

    [Fact]
    public void A_missing_quantity_or_hours_is_refused()
    {
        Assert.Equal(["lines[0].quantity"], Lines(out _, [Cat(CameraId.ToString(), null)]).Keys);
        Assert.Equal(["lines[0].labor.hours"], Lines(out _, [Labor("Survey", null)]).Keys);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("100", true)]
    [InlineData("12.34", true)]
    [InlineData("100.01", false)]
    [InlineData("-0.01", false)]
    [InlineData("12.345", false)]
    public void A_discount_is_0_to_100_with_two_decimals_and_is_never_rounded(string text, bool valid)
    {
        var discount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var errors = Lines(out _, [], discount: discount);

        Assert.Equal(valid, errors.IsValid);
        if (!valid)
        {
            Assert.Equal(["discountPercent"], errors.Keys);
        }
    }

    [Fact]
    public void A_missing_discount_is_refused_so_a_save_never_resets_it_by_accident()
    {
        Assert.Equal(["discountPercent"], Lines(out _, [], discount: null).Keys);
    }

    [Fact]
    public void An_unknown_item_is_refused_on_its_line()
    {
        Assert.Equal(["lines[1].catalogItemId"], Lines(out _, [Cat(CameraId.ToString(), 1m), Cat(Guid.NewGuid().ToString(), 1m)]).Keys);
    }

    [Theory]
    [MemberData(nameof(UnusableItems))]
    public void An_inactive_threshold_or_deposit_item_is_refused(Guid id)
    {
        Assert.Equal(["lines[0].catalogItemId"], Lines(out _, [Cat(id.ToString(), 1m)]).Keys);
    }

    public static TheoryData<Guid> UnusableItems() => new() { InactiveId, ThresholdId, DepositId };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void A_missing_or_malformed_item_id_is_refused(string? id)
    {
        Assert.Equal(["lines[0].catalogItemId"], Lines(out _, [new QuoteLineInput(id, 1m, null)]).Keys);
    }

    [Fact]
    public void A_labor_description_is_one_to_200_characters_after_trimming()
    {
        Assert.True(Lines(out _, [Labor(new string('a', 200), 1m)]).IsValid);
        Assert.Equal(["lines[0].labor.description"], Lines(out _, [Labor(new string('a', 201), 1m)]).Keys);
        Assert.Equal(["lines[0].labor.description"], Lines(out _, [Labor("   ", 1m)]).Keys);
        Assert.Equal(["lines[0].labor.description"], Lines(out _, [Labor(null, 1m)]).Keys);
        Assert.Equal(["lines[0].labor.description"], Lines(out _, [Labor("a\nb", 1m)]).Keys);
        Assert.Equal(["lines[0].labor.description"], Lines(out _, [Labor("a\0b", 1m)]).Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_labor_line_without_a_usable_rate_is_refused_and_catalog_lines_still_pass(int? rate)
    {
        var errors = Lines(out _, [Labor("Survey", 1m)], laborRate: rate);
        var catalogOnly = Lines(out var request, [Cat(CameraId.ToString(), 1m)], laborRate: rate);

        Assert.Equal(["lines[0].labor"], errors.Keys);
        Assert.Equal(["The labor rate is not set."], errors.ToDictionary()["lines[0].labor"]);
        Assert.True(catalogOnly.IsValid);
        Assert.Single(request!.Lines);
    }

    [Fact]
    public void The_version_is_required_for_a_save_but_not_for_a_calculation()
    {
        var save = Lines(out _, [], withVersion: false, expectedStatus: null);
        var calculate = Lines(out var request, [], withVersion: false, expectedStatus: null, requireVersion: false);

        Assert.Equal(["expectedStatus", "expectedUpdatedAt"], save.Keys.Order());
        Assert.True(calculate.IsValid);
        Assert.Null(request!.ExpectedStatus);
        Assert.Null(request.ExpectedUpdatedAt);
    }

    [Fact]
    public void An_unknown_expected_status_is_refused()
    {
        Assert.Equal(["expectedStatus"], Lines(out _, [], expectedStatus: "pending").Keys);
    }

    [Fact]
    public void Every_error_is_reported_at_its_own_path()
    {
        var errors = Lines(
            out var request,
            [Cat(CameraId.ToString(), 0m), Labor("", 1m), Cat(Guid.NewGuid().ToString(), 1m)],
            discount: 101m);

        Assert.Equal(
            ["discountPercent", "lines[0].quantity", "lines[1].labor.description", "lines[2].catalogItemId"],
            errors.Keys.Order());
        Assert.Null(request);
    }

    // ---- the builder's catalog ----

    [Theory]
    [InlineData("ITEM", CatalogUnitType.PerUnit, true, true)]
    [InlineData("ITEM", CatalogUnitType.FlatFee, true, true)]
    [InlineData("ITEM", CatalogUnitType.PerFoot, true, true)]
    [InlineData("ITEM", CatalogUnitType.Threshold, true, false)]
    [InlineData("ITEM", CatalogUnitType.PerUnit, false, false)]
    [InlineData("DEPOSIT-DROPS", CatalogUnitType.FlatFee, true, false)]
    [InlineData("DEPOSIT-WHOLE", CatalogUnitType.FlatFee, true, false)]
    [InlineData("DEPOSIT-ANYTHING", CatalogUnitType.PerUnit, true, false)]
    public void Which_items_may_be_put_on_a_quote(string code, CatalogUnitType unit, bool active, bool lineable)
    {
        Assert.Equal(lineable, Item(Guid.NewGuid(), code, 1m, unit, active).IsLineable);
    }

    // ---- purchased equipment ----

    [Fact]
    public void An_equipment_line_is_read_with_a_trimmed_description()
    {
        var errors = Lines(out var request, [Cat(CameraId.ToString(), 1m), Equipment("  Camera kit  ", 2m, 400m)]);

        Assert.True(errors.IsValid);
        Assert.Equal(new CustomEquipmentLine("Camera kit", 2m, 400m), request!.Lines[1]);
    }

    [Fact]
    public void Equipment_needs_no_labor_rate()
    {
        Assert.True(Lines(out _, [Equipment("Camera kit", 1m, 400m)], laborRate: null).IsValid);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("9999", true)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("1.5", false)]
    [InlineData("0.5", false)]
    [InlineData("10000", false)]
    public void An_equipment_quantity_is_whole_from_1_to_9999(string text, bool valid)
    {
        var quantity = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var errors = Lines(out _, [Equipment("Camera kit", quantity, 10m)]);

        Assert.Equal(valid, errors.IsValid);
        if (!valid)
        {
            Assert.Equal(["lines[0].equipment.quantity"], errors.Keys);
        }
    }

    [Theory]
    [InlineData("0.01", true)]
    [InlineData("400", true)]
    [InlineData("9999999999.99", true)]
    [InlineData("0", false)]
    [InlineData("-5", false)]
    [InlineData("0.001", false)]
    [InlineData("10.555", false)]
    [InlineData("10000000000", false)]
    public void An_equipment_cost_is_over_zero_at_most_the_maximum_with_two_decimals(string text, bool valid)
    {
        var cost = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var errors = Lines(out _, [Equipment("Camera kit", 1m, cost)]);

        Assert.Equal(valid, errors.IsValid);
        if (!valid)
        {
            Assert.Equal(["lines[0].equipment.unitCost"], errors.Keys);
        }
    }

    [Fact]
    public void A_missing_equipment_quantity_or_cost_is_refused_under_its_own_path()
    {
        var errors = Lines(out _, [Equipment("Camera kit", null, null)]);

        Assert.Equal(["lines[0].equipment.quantity", "lines[0].equipment.unitCost"], errors.Keys.Order());
    }

    [Fact]
    public void An_equipment_description_is_one_to_200_characters_after_trimming()
    {
        Assert.True(Lines(out _, [Equipment(new string('a', 200), 1m, 10m)]).IsValid);
        Assert.Equal(["lines[0].equipment.description"], Lines(out _, [Equipment(new string('a', 201), 1m, 10m)]).Keys);
        Assert.Equal(["lines[0].equipment.description"], Lines(out _, [Equipment("   ", 1m, 10m)]).Keys);
        Assert.Equal(["lines[0].equipment.description"], Lines(out _, [Equipment(null, 1m, 10m)]).Keys);
        Assert.Equal(["lines[0].equipment.description"], Lines(out _, [Equipment("a\nb", 1m, 10m)]).Keys);
        Assert.Equal(["lines[0].equipment.description"], Lines(out _, [Equipment("a\0b", 1m, 10m)]).Keys);
    }

    [Fact]
    public void An_equipment_line_may_not_be_marked_as_an_existing_panel()
    {
        var line = new QuoteLineInput(null, null, null, ExistingPanel: true, Equipment: new QuoteEquipmentInput("Camera kit", 1m, 10m));

        Assert.Equal(["lines[0].existingPanel"], Lines(out _, [line]).Keys);
    }

    [Fact]
    public void A_line_with_two_kinds_or_none_is_refused_with_the_three_kinds_named()
    {
        var equipmentAndCatalog = new QuoteLineInput(CameraId.ToString(), 1m, null, Equipment: new QuoteEquipmentInput("Kit", 1m, 10m));
        var equipmentAndLabor = new QuoteLineInput(null, null, new QuoteLaborInput("x", 1m), Equipment: new QuoteEquipmentInput("Kit", 1m, 10m));
        var neither = new QuoteLineInput(null, null, null);

        var errors = Lines(out _, [equipmentAndCatalog, equipmentAndLabor, neither]);

        Assert.Equal(["lines[0]", "lines[1]", "lines[2]"], errors.Keys.Order());
        Assert.All(
            errors.ToDictionary().Values,
            messages => Assert.Equal(
                ["Send one of these for each line: a catalog item with a quantity, labor with hours, or equipment with a cost."],
                messages));
    }

    [Fact]
    public void Equipment_is_refused_where_the_site_does_not_take_it()
    {
        var errors = Lines(out var request, [Cat(CameraId.ToString(), 1m), Equipment("Camera kit", 1m, 400m)], allowEquipment: false);

        Assert.Equal(["lines[1].equipment"], errors.Keys);
        Assert.Equal(["Purchased equipment is only for lan quotes."], errors.ToDictionary()["lines[1].equipment"]);
        Assert.Null(request);
    }

    // ---- the labor rate ----

    [Theory]
    [InlineData("{\"laborRate\": 50}", "50")]
    [InlineData("{\"laborRate\": 47.33}", "47.33")]
    [InlineData("{\"laborRate\": 0.01}", "0.01")]
    [InlineData("{\"laborRate\": 99.5, \"other\": 1}", "99.5")]
    public void A_usable_labor_rate_is_read(string json, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), LaborRate.FromSettings(json));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"laborRate\": \"abc\"}")]
    [InlineData("{\"laborRate\": \"50\"}")]
    [InlineData("{\"laborRate\": null}")]
    [InlineData("{\"laborRate\": 0}")]
    [InlineData("{\"laborRate\": -5}")]
    [InlineData("{\"laborRate\": 47.333}")]
    [InlineData("{\"laborRate\": 1e12}")]
    [InlineData("{\"laborRate\": true}")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("")]
    public void An_unusable_labor_rate_is_none(string json)
    {
        Assert.Null(LaborRate.FromSettings(json));
    }
}
