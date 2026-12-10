using System.Globalization;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class VehiclePriceAdminValidatorTests
{
    private const int Newest = 2027;
    private static readonly CarOptions Options = CarOptions.Instance;
    private static readonly DateTimeOffset Version = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly BuilderItem Head = new(Guid.NewGuid(), "HEAD-UNIT", "Head unit", "Audio", "each", 199m, CatalogUnitType.PerUnit, true);
    private static readonly BuilderItem Off = new(Guid.NewGuid(), "OLD", "Old", "Audio", "each", 9m, CatalogUnitType.PerUnit, false);
    private static readonly BuilderItem Deposit = new(Guid.NewGuid(), "DEPOSIT-X", "Deposit", "Fees", "each", 9m, CatalogUnitType.FlatFee, true);

    private static readonly IReadOnlyDictionary<Guid, BuilderItem> Catalog = new[] { Head, Off, Deposit }.ToDictionary(item => item.Id);

    private static VehiclePriceInput Input(
        string? make = "Honda",
        string? model = "Civic",
        int? from = 2018,
        int? to = 2022,
        string? service = "car-audio",
        decimal? hours = 1.5m,
        List<VehiclePricePartInput?>? parts = null,
        DateTimeOffset? version = null,
        decimal? adjust = null) =>
        new(make, model, from, to, service, hours, parts ?? [new VehiclePricePartInput(Head.Id.ToString(), 1m)], version, adjust);

    private static ValidationErrors Check(VehiclePriceInput? input, out VehiclePriceRequest? request, bool requireVersion = false) =>
        VehiclePriceValidator.Validate(input, Options, Newest, Catalog, requireVersion, out request);

    [Fact]
    public void A_valid_body_gives_trimmed_text_and_the_match_keys()
    {
        var errors = Check(Input(make: " Mercedes-Benz ", model: "C 300"), out var request);

        Assert.True(errors.IsValid);
        var fields = request!.Fields;
        Assert.Equal("Mercedes-Benz", fields.Make);
        Assert.Equal("mercedesbenz", fields.MakeKey);
        Assert.Equal("C 300", fields.Model);
        Assert.Equal("c300", fields.ModelKey);
        Assert.Equal(1.5m, fields.LaborHours);
        Assert.Equal(new VehiclePricePartLine(Head.Id, 1m), Assert.Single(fields.Parts));
    }

    [Fact]
    public void An_adjustment_not_sent_is_0()
    {
        Assert.True(Check(Input(), out var request).IsValid);
        Assert.Equal(0, request!.Fields.InstallMinutesAdjust);
    }

    [Theory]
    [InlineData(-240)]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(240)]
    public void An_adjustment_in_steps_of_15_from_minus_240_to_240_is_taken(int minutes)
    {
        Assert.True(Check(Input(adjust: minutes), out var request).IsValid);
        Assert.Equal(minutes, request!.Fields.InstallMinutesAdjust);
    }

    [Theory]
    [InlineData("-255")]
    [InlineData("-241")]
    [InlineData("241")]
    [InlineData("7")]
    [InlineData("-7")]
    [InlineData("22.5")]
    [InlineData("79228162514264337593543950335")]
    [InlineData("-79228162514264337593543950335")]
    public void An_adjustment_off_the_steps_or_out_of_range_is_refused_on_its_field(string text)
    {
        var errors = Check(Input(adjust: decimal.Parse(text, CultureInfo.InvariantCulture)), out var request);

        Assert.Equal(["installMinutesAdjust"], errors.Keys);
        Assert.Null(request);
    }

    [Fact]
    public void An_adjustment_does_not_make_an_entry_with_no_part_and_no_hours()
    {
        var errors = Check(Input(hours: 0m, parts: [], adjust: 60), out _);

        Assert.Equal(["parts"], errors.Keys);
    }

    [Fact]
    public void A_missing_body_reports_every_required_field_and_never_throws()
    {
        var errors = Check(null, out var request, requireVersion: true);

        Assert.Null(request);
        foreach (var key in new[] { "make", "model", "yearFrom", "yearTo", "service", "laborHours", "parts", "expectedUpdatedAt" })
        {
            Assert.Contains(key, errors.Keys);
        }
    }

    [Fact]
    public void A_make_or_model_with_no_letter_or_digit_has_no_key_and_is_refused()
    {
        var errors = Check(Input(make: "---", model: "!!"), out _);

        Assert.Contains("make", errors.Keys);
        Assert.Contains("model", errors.Keys);
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void The_make_is_at_most_the_contracts_40_characters(int length, bool valid) =>
        Assert.Equal(valid, Check(Input(make: new string('m', length)), out _).IsValid);

    [Theory]
    [InlineData(1949, 2000, false)]
    [InlineData(1950, 1950, true)]
    [InlineData(2027, 2027, true)]
    [InlineData(2028, 2028, false)]
    [InlineData(2020, 2019, false)]
    [InlineData(2020, 2020, true)]
    public void The_years_run_from_1950_to_next_year_and_from_is_not_after_to(int from, int to, bool valid) =>
        Assert.Equal(valid, Check(Input(from: from, to: to), out _).IsValid);

    [Fact]
    public void A_range_that_runs_backwards_is_an_error_on_the_last_year()
    {
        Assert.Contains("yearTo", Check(Input(from: 2021, to: 2020), out _).Keys);
    }

    [Theory]
    [InlineData("car-audio", true)]
    [InlineData("Car-Audio", false)]
    [InlineData("flux", false)]
    [InlineData("", false)]
    public void The_service_is_exactly_a_contract_value(string service, bool valid) =>
        Assert.Equal(valid, !Check(Input(service: service), out _).Keys.Contains("service"));

    [Theory]
    [InlineData("0", true)]
    [InlineData("9999.99", true)]
    [InlineData("10000", false)]
    [InlineData("-0.01", false)]
    [InlineData("1.234", false)]
    public void The_labor_hours_are_0_to_9999_99_with_two_decimals(string text, bool valid)
    {
        var hours = decimal.Parse(text, CultureInfo.InvariantCulture);
        var parts = new List<VehiclePricePartInput?> { new(Head.Id.ToString(), 1m) };

        Assert.Equal(valid, !Check(Input(hours: hours, parts: parts), out _).Keys.Contains("laborHours"));
    }

    [Fact]
    public void A_price_needs_a_part_or_labor_hours()
    {
        Assert.Contains("parts", Check(Input(hours: 0m, parts: []), out _).Keys);
        Assert.True(Check(Input(hours: 0m), out _).IsValid);
        Assert.True(Check(Input(hours: 2m, parts: []), out _).IsValid);
    }

    [Fact]
    public void Parts_are_at_most_twenty_each_an_existing_lineable_item_once_with_a_quantity()
    {
        var many = Enumerable.Range(0, 21).Select(_ => (VehiclePricePartInput?)new VehiclePricePartInput(Head.Id.ToString(), 1m)).ToList();
        Assert.Contains("parts", Check(Input(parts: many), out _).Keys);

        var errors = Check(
            Input(parts:
            [
                new VehiclePricePartInput(null, 1m),
                new VehiclePricePartInput(Guid.NewGuid().ToString(), 1m),
                new VehiclePricePartInput(Off.Id.ToString(), 1m),
                new VehiclePricePartInput(Deposit.Id.ToString(), 1m),
                new VehiclePricePartInput(Head.Id.ToString(), 0m),
                new VehiclePricePartInput(Head.Id.ToString(), 1m),
                new VehiclePricePartInput(Head.Id.ToString(), 1m),
                null,
                new VehiclePricePartInput("not-a-guid", 10000m),
                new VehiclePricePartInput(Head.Id.ToString(), 1.234m),
            ]),
            out _);

        foreach (var key in new[]
        {
            "parts[0].catalogItemId", "parts[1].catalogItemId", "parts[2].catalogItemId", "parts[3].catalogItemId",
            "parts[4].quantity", "parts[5].catalogItemId", "parts[6].catalogItemId", "parts[7]", "parts[8].catalogItemId", "parts[8].quantity", "parts[9].quantity",
        })
        {
            Assert.Contains(key, errors.Keys);
        }

        Assert.DoesNotContain("parts[4].catalogItemId", errors.Keys);
    }

    [Fact]
    public void A_save_of_an_existing_price_must_say_which_version_it_replaces()
    {
        Assert.Contains("expectedUpdatedAt", Check(Input(), out _, requireVersion: true).Keys);
        Assert.True(Check(Input(version: Version), out var request, requireVersion: true).IsValid);
        Assert.Equal(Version, request!.ExpectedUpdatedAt);
    }

    [Fact]
    public void The_messages_never_repeat_the_clients_input()
    {
        var errors = Check(Input(make: new string('x', 41) + "SECRET", service: "SECRET2"), out _);

        var all = errors.ToDictionary().Values.SelectMany(messages => messages);
        Assert.DoesNotContain(all, message => message.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public void The_active_and_delete_bodies_need_their_fields()
    {
        Assert.Contains("isActive", VehiclePriceActiveValidator.Validate(null, out _).Keys);
        Assert.Contains("expectedUpdatedAt", VehiclePriceActiveValidator.Validate(null, out _).Keys);
        Assert.True(VehiclePriceActiveValidator.Validate(new VehiclePriceActiveInput(false, Version), out var active).IsValid);
        Assert.False(active!.IsActive);
        Assert.Contains("expectedUpdatedAt", VehiclePriceDeleteValidator.Validate(null, out _).Keys);
        Assert.True(VehiclePriceDeleteValidator.Validate(new VehiclePriceDeleteInput(Version), out var expected).IsValid);
        Assert.Equal(Version, expected);
    }

    [Theory]
    [InlineData(null, null, null, true)]
    [InlineData("civic", "car-audio", "on", true)]
    [InlineData("", "", "off", true)]
    [InlineData(null, "nope", null, false)]
    [InlineData(null, null, "maybe", false)]
    public void The_list_query_checks_the_service_and_the_active_filter(string? q, string? service, string? active, bool valid) =>
        Assert.Equal(valid, VehiclePriceListQueryValidator.Validate(q, service, active, Options, out _).IsValid);
}
