using System.Globalization;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class CatalogAdminValidatorTests
{
    private static readonly DateTimeOffset Version = new(2026, 11, 20, 15, 30, 12, TimeSpan.Zero);

    private static CatalogItemInput Valid(
        string? code = "NEW-ITEM",
        string? unitType = "PerUnit",
        decimal? price = 12.5m,
        decimal? threshold = null,
        decimal? material = null,
        string? costUnitType = null,
        decimal? hours = null,
        string? url = null,
        int? sort = 0,
        string? name = "A new item",
        string? category = "Services",
        string? unitLabel = "each",
        string? description = "") =>
        new(code, name, description, category, unitType, unitLabel, price, threshold, material, costUnitType, hours, url, sort, Version);

    // ---- the list query ----

    [Fact]
    public void An_empty_list_query_shows_everything()
    {
        var errors = CatalogListQueryValidator.Validate(null, null, null, out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(new CatalogListQuery(null, CatalogActiveFilter.All, null), query);
    }

    [Theory]
    [InlineData("all", CatalogActiveFilter.All)]
    [InlineData("on", CatalogActiveFilter.On)]
    [InlineData("off", CatalogActiveFilter.Off)]
    public void The_active_filter_is_all_on_or_off(string text, CatalogActiveFilter expected)
    {
        var errors = CatalogListQueryValidator.Validate(" cam ", text, " Services ", out var query);

        Assert.True(errors.IsValid);
        Assert.Equal(new CatalogListQuery("cam", expected, "Services"), query);
    }

    [Theory]
    [InlineData("ON")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("on,off")]
    public void Any_other_active_filter_is_refused(string text)
    {
        Assert.Equal(["active"], CatalogListQueryValidator.Validate(null, text, null, out _).Keys);
    }

    [Fact]
    public void A_search_or_category_with_control_characters_or_too_long_is_refused()
    {
        Assert.Equal(["q"], CatalogListQueryValidator.Validate("a\nb", null, null, out _).Keys);
        Assert.Equal(["q"], CatalogListQueryValidator.Validate(new string('a', 101), null, null, out _).Keys);
        Assert.Equal(["category"], CatalogListQueryValidator.Validate(null, null, "a\0b", out _).Keys);
        Assert.Equal(["category"], CatalogListQueryValidator.Validate(null, null, new string('a', 101), out _).Keys);
    }

    // ---- the code ----

    [Theory]
    [InlineData("AB")]
    [InlineData("A1")]
    [InlineData("1P-PLATE-2")]
    [InlineData("CAMERA-INSTALL-2")]
    public void A_code_of_capitals_digits_and_hyphens_is_accepted(string code)
    {
        var errors = CatalogCreateValidator.Validate(Valid(code: code), out var request);

        Assert.True(errors.IsValid);
        Assert.Equal(code, request!.Code);
    }

    [Fact]
    public void A_code_of_40_characters_is_accepted_and_41_is_not()
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(code: "A" + new string('B', 39)), out _).IsValid);
        Assert.Equal(["code"], CatalogCreateValidator.Validate(Valid(code: "A" + new string('B', 40)), out _).Keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("a-b")]
    [InlineData("-AB")]
    [InlineData("AB CD")]
    [InlineData("AB_CD")]
    [InlineData("AB\n")]
    [InlineData(" AB")]
    [InlineData("ÄB")]
    [InlineData("DEPOSIT-X")]
    [InlineData("DEPOSIT-")]
    public void A_bad_code_is_refused(string? code)
    {
        Assert.Equal(["code"], CatalogCreateValidator.Validate(Valid(code: code), out _).Keys);
    }

    // ---- the fields ----

    [Fact]
    public void A_valid_new_item_is_read_whole_and_trimmed()
    {
        var input = Valid(
            name: "  Camera  ",
            description: " Line one\nline two ",
            category: " Services ",
            unitType: "PerFoot",
            unitLabel: " ft ",
            price: 1.5m,
            material: 0.2m,
            costUnitType: "PerFoot",
            hours: 0.25m,
            url: " https://example.com/a?b=1 ",
            sort: 3);

        var errors = CatalogCreateValidator.Validate(input, out var request);

        Assert.True(errors.IsValid);
        Assert.Equal(
            new CatalogFields("Camera", "Line one\nline two", "Services", CatalogUnitType.PerFoot, "ft", 1.5m, null, 0.2m, CatalogUnitType.PerFoot, 0.25m, "https://example.com/a?b=1", 3),
            request!.Fields);
    }

    [Fact]
    public void Blank_optional_fields_are_none()
    {
        var errors = CatalogCreateValidator.Validate(Valid(description: " ", unitLabel: "  ", url: " "), out var request);

        Assert.True(errors.IsValid);
        Assert.Equal("", request!.Fields.Description);
        Assert.Equal("", request.Fields.UnitLabel);
        Assert.Null(request.Fields.PurchaseUrl);
    }

    [Theory]
    [InlineData("name", null)]
    [InlineData("name", " ")]
    [InlineData("name", "a\nb")]
    [InlineData("category", null)]
    [InlineData("category", "a\0b")]
    public void A_required_line_is_refused_when_blank_or_not_one_line(string field, string? value)
    {
        var input = field == "name" ? Valid(name: value) : Valid(category: value);

        Assert.Equal([field], CatalogCreateValidator.Validate(input, out _).Keys);
    }

    [Fact]
    public void Text_lengths_are_limited()
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(name: new string('n', 200), category: new string('c', 100), unitLabel: new string('u', 50), description: new string('d', 2000)), out _).IsValid);
        Assert.Equal(["name"], CatalogCreateValidator.Validate(Valid(name: new string('n', 201)), out _).Keys);
        Assert.Equal(["category"], CatalogCreateValidator.Validate(Valid(category: new string('c', 101)), out _).Keys);
        Assert.Equal(["unitLabel"], CatalogCreateValidator.Validate(Valid(unitLabel: new string('u', 51)), out _).Keys);
        Assert.Equal(["description"], CatalogCreateValidator.Validate(Valid(description: new string('d', 2001)), out _).Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.01")]
    [InlineData("1000000")]
    [InlineData("1000000.00")]
    public void A_price_from_zero_to_a_million_with_cents_is_accepted(string text)
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(price: decimal.Parse(text, CultureInfo.InvariantCulture)), out _).IsValid);
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.005")]
    [InlineData("0.001")]
    [InlineData("1000000.01")]
    [InlineData("9999999999.99")]
    public void A_price_that_is_negative_has_more_than_cents_or_is_over_a_million_is_refused(string text)
    {
        Assert.Equal(["price"], CatalogCreateValidator.Validate(Valid(price: decimal.Parse(text, CultureInfo.InvariantCulture)), out _).Keys);
    }

    [Fact]
    public void A_missing_price_or_sort_order_is_refused()
    {
        Assert.Equal(["price"], CatalogCreateValidator.Validate(Valid(price: null), out _).Keys);
        Assert.Equal(["sortOrder"], CatalogCreateValidator.Validate(Valid(sort: null), out _).Keys);
    }

    [Fact]
    public void The_material_cost_and_labor_hours_follow_their_columns()
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(material: 1000000m, hours: 9999.99m), out _).IsValid);
        Assert.Equal(["materialCost"], CatalogCreateValidator.Validate(Valid(material: 1.001m), out _).Keys);
        Assert.Equal(["materialCost"], CatalogCreateValidator.Validate(Valid(material: -1m), out _).Keys);
        Assert.Equal(["laborHours"], CatalogCreateValidator.Validate(Valid(hours: 10000m), out _).Keys);
        Assert.Equal(["laborHours"], CatalogCreateValidator.Validate(Valid(hours: 0.001m), out _).Keys);
        Assert.Equal(["laborHours"], CatalogCreateValidator.Validate(Valid(hours: -0.5m), out _).Keys);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10000)]
    public void A_sort_order_outside_0_to_9999_is_refused(int sort)
    {
        Assert.Equal(["sortOrder"], CatalogCreateValidator.Validate(Valid(sort: sort), out _).Keys);
    }

    [Theory]
    [InlineData("PerFoot")]
    [InlineData("PerRun")]
    [InlineData("PerUnit")]
    [InlineData("FlatFee")]
    public void A_new_item_may_have_any_unit_type_but_a_threshold(string unitType)
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(unitType: unitType), out _).IsValid);
    }

    [Theory]
    [InlineData("Threshold")]
    [InlineData("perunit")]
    [InlineData("PERUNIT")]
    [InlineData("2")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("PerUnit,PerRun")]
    public void Any_other_unit_type_is_refused_for_a_new_item(string? unitType)
    {
        Assert.Equal(["unitType"], CatalogCreateValidator.Validate(Valid(unitType: unitType), out _).Keys);
    }

    [Theory]
    [InlineData("Threshold")]
    [InlineData("flatfee")]
    [InlineData("7")]
    public void The_cost_unit_type_is_from_the_enum_too(string costUnitType)
    {
        Assert.Equal(["costUnitType"], CatalogCreateValidator.Validate(Valid(costUnitType: costUnitType), out _).Keys);
    }

    [Fact]
    public void A_threshold_amount_belongs_to_a_threshold_item_only()
    {
        Assert.Equal(["thresholdAmount"], CatalogCreateValidator.Validate(Valid(threshold: 100m), out _).Keys);
    }

    [Theory]
    [InlineData("https://example.com/x")]
    [InlineData("http://example.com")]
    public void A_purchase_url_that_is_http_or_https_is_accepted(string url)
    {
        Assert.True(CatalogCreateValidator.Validate(Valid(url: url), out _).IsValid);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("ftp://example.com/x")]
    [InlineData("example.com/x")]
    [InlineData("/relative")]
    [InlineData("https://exa mple.com")]
    [InlineData("https://example.com/\nx")]
    [InlineData("//example.com")]
    public void A_purchase_url_that_is_not_an_absolute_http_address_is_refused(string url)
    {
        Assert.Equal(["purchaseUrl"], CatalogCreateValidator.Validate(Valid(url: url), out _).Keys);
    }

    [Fact]
    public void A_purchase_url_is_at_most_2000_characters()
    {
        var long2000 = "https://example.com/" + new string('a', 2000 - 20);
        Assert.True(CatalogCreateValidator.Validate(Valid(url: long2000), out _).IsValid);
        Assert.Equal(["purchaseUrl"], CatalogCreateValidator.Validate(Valid(url: long2000 + "a"), out _).Keys);
    }

    [Fact]
    public void A_null_body_names_every_required_field()
    {
        var keys = CatalogCreateValidator.Validate(null, out _).Keys;

        Assert.Contains("code", keys);
        Assert.Contains("name", keys);
        Assert.Contains("category", keys);
        Assert.Contains("unitType", keys);
        Assert.Contains("price", keys);
        Assert.Contains("sortOrder", keys);
    }

    // ---- an update ----

    [Fact]
    public void An_update_needs_the_version_and_keeps_a_code_it_was_sent()
    {
        var withoutVersion = Valid(code: null) with { ExpectedUpdatedAt = null };
        Assert.Equal(["expectedUpdatedAt"], CatalogUpdateValidator.Validate(withoutVersion, CatalogUnitType.PerUnit, out _).Keys);

        var errors = CatalogUpdateValidator.Validate(Valid(code: "WHATEVER"), CatalogUnitType.PerUnit, out var request);
        Assert.True(errors.IsValid);
        Assert.Equal("WHATEVER", request!.Code);
        Assert.Equal(Version, request.ExpectedUpdatedAt);
    }

    [Fact]
    public void A_threshold_item_keeps_its_unit_type_and_must_have_a_threshold_amount()
    {
        var ok = CatalogUpdateValidator.Validate(Valid(unitType: "Threshold", threshold: 100m), CatalogUnitType.Threshold, out var request);
        Assert.True(ok.IsValid);
        Assert.Equal(CatalogUnitType.Threshold, request!.Fields.UnitType);
        Assert.Equal(100m, request.Fields.ThresholdAmount);

        Assert.Equal(["thresholdAmount"], CatalogUpdateValidator.Validate(Valid(unitType: "Threshold", threshold: null), CatalogUnitType.Threshold, out _).Keys);
        Assert.Equal(["thresholdAmount"], CatalogUpdateValidator.Validate(Valid(unitType: "Threshold", threshold: -1m), CatalogUnitType.Threshold, out _).Keys);
        Assert.Equal(["thresholdAmount"], CatalogUpdateValidator.Validate(Valid(unitType: "Threshold", threshold: 1.005m), CatalogUnitType.Threshold, out _).Keys);
    }

    [Fact]
    public void An_item_that_is_not_a_threshold_cannot_become_one()
    {
        Assert.Equal(["unitType"], CatalogUpdateValidator.Validate(Valid(unitType: "Threshold", threshold: 100m), CatalogUnitType.PerUnit, out _).Keys);
    }

    // ---- turning on and off, deleting ----

    [Fact]
    public void Turning_on_or_off_needs_the_state_and_the_version()
    {
        Assert.True(CatalogActiveValidator.Validate(new CatalogActiveInput(false, Version), out var request).IsValid);
        Assert.Equal(new CatalogActiveRequest(false, Version), request);
        Assert.Equal(["isActive", "expectedUpdatedAt"], CatalogActiveValidator.Validate(new CatalogActiveInput(null, null), out _).Keys);
        Assert.Equal(["isActive", "expectedUpdatedAt"], CatalogActiveValidator.Validate(null, out _).Keys);
    }

    [Fact]
    public void A_delete_needs_the_version()
    {
        Assert.True(CatalogDeleteValidator.Validate(new CatalogDeleteInput(Version), out var expected).IsValid);
        Assert.Equal(Version, expected);
        Assert.Equal(["expectedUpdatedAt"], CatalogDeleteValidator.Validate(new CatalogDeleteInput(null), out _).Keys);
        Assert.Equal(["expectedUpdatedAt"], CatalogDeleteValidator.Validate(null, out _).Keys);
    }

    // ---- what the public quote needs ----

    [Fact]
    public void Every_code_the_public_quote_prices_is_protected_and_no_other_is()
    {
        foreach (var code in PriceCodes.All)
        {
            Assert.True(CatalogRules.IsProtected(code), code);
        }

        Assert.False(CatalogRules.IsProtected("CAMERA-INSTALL"));
        Assert.False(CatalogRules.IsProtected("cat6-run"));
    }

    // ---- the parts list ----

    private static readonly Guid Parent = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-0000000000c3");
    private static readonly Guid D = Guid.Parse("00000000-0000-0000-0000-0000000000d4");
    private static readonly Guid Elsewhere = Guid.Parse("00000000-0000-0000-0000-0000000000e5");

    private static readonly HashSet<Guid> SiteItems = [Parent, B, C, D];

    private static CatalogComponentsInput Parts(params (string? Id, decimal? Quantity)[] parts) =>
        new([.. parts.Select(p => (CatalogComponentInput?)new CatalogComponentInput(p.Id, p.Quantity))], Version);

    private static ValidationErrors Check(
        CatalogComponentsInput? input,
        out CatalogComponentsRequest? request,
        Dictionary<Guid, IReadOnlyList<Guid>>? edges = null) =>
        CatalogComponentsValidator.Validate(input, Parent, SiteItems, edges ?? [], out request);

    [Fact]
    public void A_set_of_parts_is_read_in_order()
    {
        var errors = Check(Parts((B.ToString(), 2m), (C.ToString(), 0.5m)), out var request);

        Assert.True(errors.IsValid);
        Assert.Equal([new CatalogComponentLine(B, 2m), new CatalogComponentLine(C, 0.5m)], request!.Components);
        Assert.Equal(Version, request.ExpectedUpdatedAt);
    }

    [Fact]
    public void An_empty_set_is_allowed_and_a_missing_one_is_not()
    {
        Assert.True(Check(Parts(), out var request).IsValid);
        Assert.Empty(request!.Components);
        Assert.Equal(["components", "expectedUpdatedAt"], Check(null, out _).Keys);
        Assert.Equal(["components"], Check(new CatalogComponentsInput(null, Version), out _).Keys);
    }

    [Fact]
    public void A_set_has_at_most_50_parts()
    {
        var ids = Enumerable.Range(1, 51).Select(i => Guid.Parse($"00000000-0000-0000-0000-{i:D12}")).ToList();
        HashSet<Guid> site = [.. ids, Parent];
        CatalogComponentsInput Of(int count) =>
            new([.. ids.Take(count).Select(id => (CatalogComponentInput?)new CatalogComponentInput(id.ToString(), 1m))], Version);

        Assert.True(CatalogComponentsValidator.Validate(Of(50), Parent, site, new Dictionary<Guid, IReadOnlyList<Guid>>(), out _).IsValid);
        Assert.Equal(["components"], CatalogComponentsValidator.Validate(Of(51), Parent, site, new Dictionary<Guid, IReadOnlyList<Guid>>(), out _).Keys);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("{00000000-0000-0000-0000-0000000000b2}")]
    [InlineData("00000000000000000000000000b2b2b2")]
    public void A_component_id_that_is_not_a_hyphenated_guid_is_refused(string? id)
    {
        Assert.Equal(["components[0].componentId"], Check(Parts((id, 1m)), out _).Keys);
    }

    [Fact]
    public void Another_sites_item_is_refused_like_a_missing_one()
    {
        Assert.Equal(["components[1].componentId"], Check(Parts((B.ToString(), 1m), (Elsewhere.ToString(), 1m)), out _).Keys);
    }

    [Fact]
    public void An_item_cannot_be_a_part_of_itself_or_be_listed_twice()
    {
        Assert.Equal(["components[0].componentId"], Check(Parts((Parent.ToString(), 1m)), out _).Keys);
        Assert.Equal(["components[1].componentId"], Check(Parts((B.ToString(), 1m), (B.ToString(), 2m)), out _).Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("10000")]
    [InlineData("9999.991")]
    public void A_quantity_over_zero_with_two_decimals_up_to_9999_99_only(string text)
    {
        Assert.Equal(["components[0].quantity"], Check(Parts((B.ToString(), decimal.Parse(text, CultureInfo.InvariantCulture))), out _).Keys);
    }

    [Fact]
    public void A_missing_quantity_is_refused()
    {
        Assert.Equal(["components[0].quantity"], Check(Parts((B.ToString(), null)), out _).Keys);
    }

    [Fact]
    public void The_largest_and_smallest_quantities_are_accepted()
    {
        Assert.True(Check(Parts((B.ToString(), 9999.99m), (C.ToString(), 0.01m)), out _).IsValid);
    }

    [Fact]
    public void A_null_entry_is_refused_by_position()
    {
        var input = new CatalogComponentsInput([null], Version);

        Assert.Equal(["components[0]"], Check(input, out _).Keys);
    }

    [Fact]
    public void A_part_that_already_needs_this_item_would_make_a_loop()
    {
        // B needs the parent: the parent cannot need B.
        var edges = new Dictionary<Guid, IReadOnlyList<Guid>> { [B] = [Parent] };

        Assert.Equal(["components[0].componentId"], Check(Parts((B.ToString(), 1m)), out _, edges).Keys);
    }

    [Fact]
    public void A_loop_through_three_items_is_found()
    {
        // B needs C, C needs D, D needs the parent.
        var edges = new Dictionary<Guid, IReadOnlyList<Guid>> { [B] = [C], [C] = [D], [D] = [Parent] };

        Assert.Equal(["components[0].componentId", "components[1].componentId"], Check(Parts((D.ToString(), 1m), (B.ToString(), 1m)), out _, edges).Keys);
        Assert.Equal(["components[0].componentId"], Check(Parts((C.ToString(), 1m)), out _, edges).Keys);
    }

    [Fact]
    public void Sharing_a_part_is_not_a_loop()
    {
        // B and C both need D: the parent may need B and C.
        var edges = new Dictionary<Guid, IReadOnlyList<Guid>> { [B] = [D], [C] = [D] };

        Assert.True(Check(Parts((B.ToString(), 1m), (C.ToString(), 1m), (D.ToString(), 1m)), out _, edges).IsValid);
    }

    [Fact]
    public void A_loop_elsewhere_in_the_graph_does_not_hang_the_search()
    {
        // B and C already need each other (data from before this check): the search ends, and does not reach the parent.
        var edges = new Dictionary<Guid, IReadOnlyList<Guid>> { [B] = [C], [C] = [B] };

        Assert.True(Check(Parts((B.ToString(), 1m)), out _, edges).IsValid);
        Assert.False(CatalogGraph.Reaches(edges, B, Parent));
        Assert.True(CatalogGraph.Reaches(edges, B, C));
        Assert.True(CatalogGraph.Reaches(edges, B, B));
    }
}
