using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Validation;

public class CarValidatorTests
{
    private static readonly CarOptions Options = CarOptions.Instance;

    // The newest model year the clock allows: next year.
    private const int Newest = 2027;

    private static VehicleInput Vehicle() => new(2019, "Ford", "F-150", "XLT");

    private static CarConsultationInput Consultation(
        VehicleInput? vehicle = null,
        List<string?>? services = null,
        string? message = null,
        string? honeypot = null) =>
        new(
            new CustomerInput("Jane O'Neil-Smith", "jane@example.com", "(555) 123-4567"),
            vehicle ?? Vehicle(),
            services ?? ["car-audio", "remote-start"],
            message,
            honeypot);

    private static CarQuoteInput Quote(
        VehicleInput? vehicle = null,
        List<string?>? services = null,
        string? equipment = "we-supply",
        string? description = null,
        string? kind = "car-install",
        string? honeypot = null) =>
        new(
            new CustomerInput("Jane O'Neil-Smith", "jane@example.com", null),
            kind,
            vehicle ?? Vehicle(),
            services ?? ["car-audio"],
            equipment,
            description,
            honeypot);

    private static ValidationErrors CheckConsultation(CarConsultationInput? input) =>
        CarConsultationValidator.Validate(input, Options, Newest);

    private static ValidationErrors CheckQuote(CarQuoteInput? input) => CarQuoteValidator.Validate(input, Options, Newest);

    [Fact]
    public void A_valid_consultation_and_quote_have_no_errors()
    {
        Assert.True(CheckConsultation(Consultation(message: "Sounds great")).IsValid);
        Assert.True(CheckQuote(Quote(description: "Two subs")).IsValid);
    }

    [Fact]
    public void A_missing_body_reports_every_required_field_and_never_throws()
    {
        var consultation = CheckConsultation(null);
        Assert.Contains("customer.name", consultation.Keys);
        Assert.Contains("customer.email", consultation.Keys);
        Assert.Contains("vehicle.year", consultation.Keys);
        Assert.Contains("vehicle.make", consultation.Keys);
        Assert.Contains("vehicle.model", consultation.Keys);
        Assert.Contains("interestedServices", consultation.Keys);

        var quote = CheckQuote(new CarQuoteInput(null, null, null, null, null, null, null));
        Assert.Contains("customer.email", quote.Keys);
        Assert.Contains("kind", quote.Keys);
        Assert.Contains("vehicle.year", quote.Keys);
        Assert.Contains("services", quote.Keys);
        Assert.Contains("equipment", quote.Keys);
    }

    [Theory]
    [InlineData(1949, false)]
    [InlineData(1950, true)]
    [InlineData(2027, true)]
    [InlineData(2028, false)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    public void The_year_is_1950_to_next_year(int year, bool valid)
    {
        var vehicle = Vehicle() with { Year = year };

        Assert.Equal(valid, CheckConsultation(Consultation(vehicle)).IsValid);
        Assert.Equal(valid, CheckQuote(Quote(vehicle)).IsValid);
        Assert.Equal(valid, !CheckQuote(Quote(vehicle)).Keys.Contains("vehicle.year"));
    }

    [Fact]
    public void A_missing_year_is_an_error()
    {
        Assert.Contains("vehicle.year", CheckQuote(Quote(Vehicle() with { Year = null })).Keys);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void The_make_is_1_to_40_characters(int length, bool valid)
    {
        var vehicle = Vehicle() with { Make = new string('m', length) };

        Assert.Equal(valid, !CheckQuote(Quote(vehicle)).Keys.Contains("vehicle.make"));
        Assert.Equal(valid, !CheckConsultation(Consultation(vehicle)).Keys.Contains("vehicle.make"));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void The_model_is_1_to_60_characters(int length, bool valid)
    {
        Assert.Equal(valid, !CheckQuote(Quote(Vehicle() with { Model = new string('m', length) })).Keys.Contains("vehicle.model"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("XLT", true)]
    public void The_trim_is_optional(string? trim, bool valid)
    {
        Assert.Equal(valid, CheckQuote(Quote(Vehicle() with { Trim = trim })).IsValid);
    }

    [Fact]
    public void A_trim_over_60_characters_is_refused()
    {
        Assert.True(CheckQuote(Quote(Vehicle() with { Trim = new string('t', 60) })).IsValid);
        Assert.Contains("vehicle.trim", CheckQuote(Quote(Vehicle() with { Trim = new string('t', 61) })).Keys);
    }

    [Theory]
    [InlineData("Ford\nF")]
    [InlineData("Fo\u0007rd")]
    [InlineData("For\u2028d")]
    public void Control_characters_in_a_vehicle_line_are_refused(string make)
    {
        Assert.Contains("vehicle.make", CheckQuote(Quote(Vehicle() with { Make = make })).Keys);
        Assert.Contains("vehicle.make", CheckConsultation(Consultation(Vehicle() with { Make = make })).Keys);
    }

    [Fact]
    public void A_vehicle_line_is_trimmed_before_its_length_is_counted()
    {
        Assert.True(CheckQuote(Quote(Vehicle() with { Make = "  " + new string('m', 40) + "  " })).IsValid);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void One_to_four_services_are_chosen(int count, bool valid)
    {
        string[] pool = ["car-audio", "remote-start", "security", "lighting", "car-audio"];
        List<string?> chosen = [.. pool.Take(count)];
        if (count == 5)
        {
            chosen = [.. pool.Take(4), "lighting"];
        }

        var consultation = CheckConsultation(Consultation(services: chosen));
        var quote = CheckQuote(Quote(services: chosen));

        Assert.Equal(valid, !consultation.Keys.Contains("interestedServices"));
        Assert.Equal(valid, !quote.Keys.Contains("services"));
    }

    [Fact]
    public void A_duplicate_unknown_or_null_service_is_refused_on_its_own_entry()
    {
        var duplicate = CheckQuote(Quote(services: ["car-audio", "car-audio"]));
        Assert.Contains("services[1]", duplicate.Keys);

        var unknown = CheckConsultation(Consultation(services: ["car-audio", "teleporter"]));
        Assert.Contains("interestedServices[1]", unknown.Keys);

        var nothing = CheckQuote(Quote(services: [null]));
        Assert.Contains("services[0]", nothing.Keys);

        Assert.Contains("interestedServices[0]", CheckConsultation(Consultation(services: ["Car-Audio"])).Keys);
    }

    [Theory]
    [InlineData("we-supply", true)]
    [InlineData("not-sure", true)]
    [InlineData("We-Supply", false)]
    [InlineData("nope", false)]
    [InlineData(null, false)]
    public void The_equipment_is_one_of_the_list(string? equipment, bool valid)
    {
        Assert.Equal(valid, !CheckQuote(Quote(equipment: equipment)).Keys.Contains("equipment"));
    }

    [Theory]
    [InlineData("car-install", true)]
    [InlineData("drops-only", false)]
    [InlineData("whole-home", false)]
    [InlineData(null, false)]
    public void The_only_kind_is_car_install(string? kind, bool valid)
    {
        Assert.Equal(valid, !CheckQuote(Quote(kind: kind)).Keys.Contains("kind"));
    }

    [Theory]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public void The_description_and_the_message_are_at_most_2000_characters(int length, bool valid)
    {
        var text = new string('d', length);

        Assert.Equal(valid, !CheckQuote(Quote(description: text)).Keys.Contains("description"));
        Assert.Equal(valid, !CheckConsultation(Consultation(message: text)).Keys.Contains("message"));
    }

    [Fact]
    public void Line_breaks_are_fine_in_a_description_but_other_control_characters_are_not()
    {
        Assert.True(CheckQuote(Quote(description: "one\r\ntwo\tthree")).IsValid);
        Assert.Contains("description", CheckQuote(Quote(description: "a\u0000b")).Keys);
        Assert.Contains("message", CheckConsultation(Consultation(message: "a\u001bb")).Keys);
    }

    [Fact]
    public void A_filled_honeypot_is_refused()
    {
        Assert.Contains("honeypot", CheckConsultation(Consultation(honeypot: "x")).Keys);
        Assert.Contains("honeypot", CheckQuote(Quote(honeypot: "x")).Keys);
    }

    [Fact]
    public void The_customer_rules_are_lans()
    {
        var consultation = Consultation() with { Customer = new CustomerInput("J", "a@mailinator.com", "abc") };

        var errors = CheckConsultation(consultation);

        Assert.Contains("customer.name", errors.Keys);
        Assert.Contains("customer.email", errors.Keys);
        Assert.Contains("customer.phone", errors.Keys);
    }

    [Fact]
    public void The_messages_never_repeat_the_clients_input()
    {
        var errors = CheckQuote(Quote(Vehicle() with { Make = new string('x', 41) + "SECRET" }, equipment: "SECRET2"));

        var all = errors.ToDictionary().Values.SelectMany(messages => messages);
        Assert.DoesNotContain(all, message => message.Contains("SECRET", StringComparison.Ordinal));
    }

    private static ValidationErrors CheckCalculate(CarCalculateInput? input) => CarCalculateValidator.Validate(input, Options, Newest);

    [Fact]
    public void A_valid_calculate_body_has_no_errors_and_needs_no_customer()
    {
        Assert.True(CheckCalculate(new CarCalculateInput(Vehicle(), ["car-audio"], "we-supply")).IsValid);
    }

    [Fact]
    public void A_missing_calculate_body_reports_the_same_keys_as_the_quote()
    {
        var errors = CheckCalculate(null);

        Assert.Contains("vehicle.year", errors.Keys);
        Assert.Contains("vehicle.make", errors.Keys);
        Assert.Contains("vehicle.model", errors.Keys);
        Assert.Contains("services", errors.Keys);
        Assert.Contains("equipment", errors.Keys);
        Assert.DoesNotContain("customer.email", errors.Keys);
        Assert.DoesNotContain("honeypot", errors.Keys);
    }

    [Fact]
    public void The_calculate_rules_are_the_quotes()
    {
        var input = new CarCalculateInput(Vehicle() with { Year = 1949, Make = new string('m', 41) }, ["car-audio", "car-audio", "nope"], "maybe");

        var calculate = CheckCalculate(input).ToDictionary();
        var quote = CheckQuote(Quote(input.Vehicle, [.. input.Services!], input.Equipment)).ToDictionary();

        foreach (var key in calculate.Keys)
        {
            Assert.Equal(quote[key], calculate[key]);
        }

        Assert.Contains("services[1]", calculate.Keys);
        Assert.Contains("services[2]", calculate.Keys);
        Assert.Contains("equipment", calculate.Keys);
    }
}
