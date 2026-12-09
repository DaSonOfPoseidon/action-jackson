namespace ActionJackson.Core.Validation;

// Checks a car consultation request against the contract. Pure: no clock, no I/O, no ASP.NET types. newestYear is
// the newest model year taken (next year, from the caller's clock).
public static class CarConsultationValidator
{
    public static ValidationErrors Validate(CarConsultationInput? input, CarOptions options, int newestYear)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new ValidationErrors();

        CustomerRules.Validate(input?.Customer, errors);
        CarRules.Vehicle(errors, input?.Vehicle, options, newestYear);
        FieldRules.ChoiceList(
            errors,
            "interestedServices",
            input?.InterestedServices,
            options.Consultation.InterestedServices,
            options.Limits.Services.Min,
            options.Limits.Services.Max,
            "services");
        FieldRules.OptionalText(errors, "message", input?.Message, options.Limits.TextLength, "Message");
        FieldRules.Honeypot(errors, input?.Honeypot);
        return errors;
    }
}

// Checks a car quote request against the contract. The request has no price: the admin prices it by hand.
public static class CarQuoteValidator
{
    public static ValidationErrors Validate(CarQuoteInput? input, CarOptions options, int newestYear)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new ValidationErrors();

        CustomerRules.Validate(input?.Customer, errors);
        FieldRules.InList(errors, "kind", input?.Kind, options.Quote.Kinds, "kind");
        CarRules.Vehicle(errors, input?.Vehicle, options, newestYear);
        CarRules.Services(errors, input?.Services, options);
        CarRules.Equipment(errors, input?.Equipment, options);
        FieldRules.OptionalText(errors, "description", input?.Description, options.Limits.TextLength, "Description");
        FieldRules.Honeypot(errors, input?.Honeypot);
        return errors;
    }
}

// Checks the car quote's price check against the contract: the vehicle, the services and the equipment answer, with the same
// rules and keys as the quote itself. No customer and no honeypot: it writes nothing.
public static class CarCalculateValidator
{
    public static ValidationErrors Validate(CarCalculateInput? input, CarOptions options, int newestYear)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new ValidationErrors();

        CarRules.Vehicle(errors, input?.Vehicle, options, newestYear);
        CarRules.Services(errors, input?.Services, options);
        CarRules.Equipment(errors, input?.Equipment, options);
        return errors;
    }
}

// The vehicle both car forms ask for.
internal static class CarRules
{
    public static void Vehicle(ValidationErrors errors, VehicleInput? vehicle, CarOptions options, int newestYear)
    {
        var limits = options.Limits;
        if (vehicle?.Year is not { } year || year < limits.VehicleYearMin || year > newestYear)
        {
            errors.Add("vehicle.year", $"Year must be between {limits.VehicleYearMin} and {newestYear}.");
        }

        FieldRules.RequiredLine(errors, "vehicle.make", vehicle?.Make, limits.Make.Max, "Make");
        FieldRules.RequiredLine(errors, "vehicle.model", vehicle?.Model, limits.Model.Max, "Model");
        FieldRules.OptionalLine(errors, "vehicle.trim", vehicle?.Trim, limits.Trim.Max, "Trim");
    }

    public static void Services(ValidationErrors errors, List<string?>? services, CarOptions options) =>
        FieldRules.ChoiceList(
            errors,
            "services",
            services,
            options.Quote.Services,
            options.Limits.Services.Min,
            options.Limits.Services.Max,
            "services");

    public static void Equipment(ValidationErrors errors, string? equipment, CarOptions options) =>
        FieldRules.InList(errors, "equipment", equipment, options.Quote.Equipment, "equipment option");
}
