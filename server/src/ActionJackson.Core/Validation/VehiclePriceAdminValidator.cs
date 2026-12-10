using System.Globalization;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Validation;

// The limits of the car site's vehicle price list that more than one place needs.
public static class VehiclePriceRules
{
    public const int MaxParts = 20;

    // numeric(6,2) for the labor hours, and the quantity of a part (numeric(10,2) holds more; the catalog's limit is the same).
    public const decimal MaxHours = 9999.99m;
    public const decimal MaxQuantity = 9999.99m;

    // The list read by one page is cut here.
    public const int MaxListed = 1000;
}

// The checked parameters of GET /api/admin/{site}/vehicle-prices.
public sealed record VehiclePriceListQuery(string? Search, string? Service, CatalogActiveFilter Active);

public static class VehiclePriceListQueryValidator
{
    // Every argument is the raw query-string text, or null when the parameter is absent; blank counts as absent. The errors are
    // keyed by the parameter's name.
    public static ValidationErrors Validate(string? q, string? service, string? active, CarOptions options, out VehiclePriceListQuery? query)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new ValidationErrors();
        query = null;

        var search = ListParameters.ParseSearch(errors, q);

        string? chosen = null;
        if (!string.IsNullOrWhiteSpace(service))
        {
            if (options.Quote.Services.Has(service))
            {
                chosen = service;
            }
            else
            {
                errors.Add("service", "Choose a service from the list.");
            }
        }

        var filter = CatalogActiveFilter.All;
        if (!string.IsNullOrWhiteSpace(active))
        {
            switch (active)
            {
                case "all":
                    break;
                case "on":
                    filter = CatalogActiveFilter.On;
                    break;
                case "off":
                    filter = CatalogActiveFilter.Off;
                    break;
                default:
                    errors.Add("active", "Choose all, on or off.");
                    break;
            }
        }

        if (errors.IsValid)
        {
            query = new VehiclePriceListQuery(search, chosen, filter);
        }

        return errors;
    }
}

// The body of POST /api/admin/car/vehicle-prices and PUT /api/admin/car/vehicle-prices/{id}: every editable field and the
// whole parts list. ExpectedUpdatedAt is the entry's version, for the PUT.
public sealed record VehiclePriceInput(
    string? Make,
    string? Model,
    int? YearFrom,
    int? YearTo,
    string? Service,
    decimal? LaborHours,
    List<VehiclePricePartInput?>? Parts,
    DateTimeOffset? ExpectedUpdatedAt,
    decimal? InstallMinutesAdjust = null);

public sealed record VehiclePricePartInput(string? CatalogItemId, decimal? Quantity);

public sealed record VehiclePricePartLine(Guid CatalogItemId, decimal Quantity);

// Make and Model are the trimmed text as typed (for display); the keys are what is matched (VehicleKey, the one copy).
public sealed record VehiclePriceFields(
    string Make,
    string Model,
    string MakeKey,
    string ModelKey,
    int YearFrom,
    int YearTo,
    string Service,
    decimal LaborHours,
    IReadOnlyList<VehiclePricePartLine> Parts,
    int InstallMinutesAdjust = 0);

public sealed record VehiclePriceRequest(VehiclePriceFields Fields, DateTimeOffset? ExpectedUpdatedAt);

public static class VehiclePriceValidator
{
    // catalog is every item of the car site, by id (never another site's), read by the caller after it took the site's catalog-parts
    // lock, so an item that was deleted a moment ago is already missing from it. newestYear is next year by the caller's clock.
    // requireVersion is true for a save of an existing entry, which must say which version it is replacing.
    public static ValidationErrors Validate(
        VehiclePriceInput? input,
        CarOptions options,
        int newestYear,
        IReadOnlyDictionary<Guid, BuilderItem> catalog,
        bool requireVersion,
        out VehiclePriceRequest? request)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(catalog);
        var errors = new ValidationErrors();
        request = null;
        var limits = options.Limits;

        var make = FieldRules.RequiredLine(errors, "make", input?.Make, limits.Make.Max, "Make");
        var model = FieldRules.RequiredLine(errors, "model", input?.Model, limits.Model.Max, "Model");
        var makeKey = KeyOf(errors, "make", make, "Make");
        var modelKey = KeyOf(errors, "model", model, "Model");

        var from = Year(errors, "yearFrom", input?.YearFrom, limits.VehicleYearMin, newestYear);
        var to = Year(errors, "yearTo", input?.YearTo, limits.VehicleYearMin, newestYear);
        if (from is { } first && to is { } last && first > last)
        {
            errors.Add("yearTo", "The last year can't be before the first year.");
        }

        if (!options.Quote.Services.Has(input?.Service))
        {
            errors.Add("service", "Choose a service from the list.");
        }

        var hours = 0m;
        if (input?.LaborHours is not { } sentHours)
        {
            errors.Add("laborHours", "Send the labor hours, 0 for none.");
        }
        else if (sentHours < 0m || sentHours > VehiclePriceRules.MaxHours || !Money.IsCents(sentHours))
        {
            errors.Add("laborHours", $"The labor hours must be from 0 to {VehiclePriceRules.MaxHours.ToString("0.00", CultureInfo.InvariantCulture)}, with at most 2 decimals.");
        }
        else
        {
            hours = sentHours;
        }

        // Minutes added to (or, negative, taken from) the service's base time when a car install is booked for this vehicle. Not
        // sent is 0. It is not a price: an entry with no part and no labor hours is still refused below.
        var adjust = 0;
        if (input?.InstallMinutesAdjust is { } sentAdjust)
        {
            var adjustLimit = limits.Booking.InstallAdjustMinutes!;
            if (sentAdjust != decimal.Truncate(sentAdjust) || !adjustLimit.Allows((int)Math.Clamp(sentAdjust, int.MinValue, int.MaxValue)))
            {
                errors.Add(
                    "installMinutesAdjust",
                    $"The install time adjustment must be a whole number of minutes from {adjustLimit.Min} to {adjustLimit.Max}, in steps of {adjustLimit.Step}.");
            }
            else
            {
                adjust = (int)sentAdjust;
            }
        }

        var parts = new List<VehiclePricePartLine>();
        if (input?.Parts is null)
        {
            errors.Add("parts", "Send the parts (an empty list for none).");
        }
        else if (input.Parts.Count > VehiclePriceRules.MaxParts)
        {
            errors.Add("parts", $"A price has at most {VehiclePriceRules.MaxParts} parts.");
        }
        else
        {
            var seen = new HashSet<Guid>();
            for (var i = 0; i < input.Parts.Count; i++)
            {
                var path = $"parts[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (CheckPart(errors, path, input.Parts[i], catalog, seen) is { } line)
                {
                    parts.Add(line);
                }
            }

            if (input.Parts.Count == 0 && hours <= 0m && errors.Keys.All(key => key != "laborHours"))
            {
                errors.Add("parts", "Add a part or give the labor hours: a price with neither charges nothing.");
            }
        }

        if (requireVersion && input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the price had when you opened it.");
        }

        if (errors.IsValid)
        {
            request = new VehiclePriceRequest(
                new VehiclePriceFields(make!, model!, makeKey!, modelKey!, from!.Value, to!.Value, input!.Service!, hours, parts, adjust),
                input.ExpectedUpdatedAt);
        }

        return errors;
    }

    // The key of a make or model: it must keep a letter or a digit, or nothing could ever match it.
    private static string? KeyOf(ValidationErrors errors, string path, string? text, string label)
    {
        if (text is null)
        {
            return null;
        }

        var key = VehicleKey.Normalize(text);
        if (key.Length == 0)
        {
            errors.Add(path, $"{label} needs at least one letter or digit.");
            return null;
        }

        return key;
    }

    private static int? Year(ValidationErrors errors, string path, int? value, int oldest, int newest)
    {
        if (value is not { } year || year < oldest || year > newest)
        {
            errors.Add(path, $"The year must be a whole number from {oldest.ToString(CultureInfo.InvariantCulture)} to {newest.ToString(CultureInfo.InvariantCulture)}.");
            return null;
        }

        return year;
    }

    private static VehiclePricePartLine? CheckPart(
        ValidationErrors errors,
        string path,
        VehiclePricePartInput? part,
        IReadOnlyDictionary<Guid, BuilderItem> catalog,
        HashSet<Guid> seen)
    {
        if (part is null)
        {
            errors.Add(path, "Send an item with a quantity.");
            return null;
        }

        var idOk = false;
        Guid id = default;
        if (part.CatalogItemId is null || !Guid.TryParseExact(part.CatalogItemId, "D", out id) || id == Guid.Empty)
        {
            errors.Add($"{path}.catalogItemId", "Choose an item.");
        }
        else if (!catalog.TryGetValue(id, out var item))
        {
            errors.Add($"{path}.catalogItemId", "That item does not exist.");
        }
        else if (!item.IsLineable)
        {
            errors.Add($"{path}.catalogItemId", "That item can't be put on a quote: it is turned off or is a deposit.");
        }
        else if (!seen.Add(id))
        {
            errors.Add($"{path}.catalogItemId", "Each part can be listed once.");
        }
        else
        {
            idOk = true;
        }

        var quantityOk = false;
        decimal quantity = 0m;
        if (part.Quantity is not { } sent)
        {
            errors.Add($"{path}.quantity", "The quantity is required.");
        }
        else if (sent <= 0m || sent > VehiclePriceRules.MaxQuantity || !Money.IsCents(sent))
        {
            errors.Add($"{path}.quantity", "The quantity must be over 0 and at most 9999.99, with at most 2 decimals.");
        }
        else
        {
            quantity = sent;
            quantityOk = true;
        }

        return idOk && quantityOk ? new VehiclePricePartLine(id, quantity) : null;
    }
}

// The body of PATCH /api/admin/car/vehicle-prices/{id}/active.
public sealed record VehiclePriceActiveInput(bool? IsActive, DateTimeOffset? ExpectedUpdatedAt);

public sealed record VehiclePriceActiveRequest(bool IsActive, DateTimeOffset ExpectedUpdatedAt);

public static class VehiclePriceActiveValidator
{
    public static ValidationErrors Validate(VehiclePriceActiveInput? input, out VehiclePriceActiveRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;

        if (input?.IsActive is null)
        {
            errors.Add("isActive", "Send true to turn the price on or false to turn it off.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the price had when you opened it.");
        }

        if (errors.IsValid)
        {
            request = new VehiclePriceActiveRequest(input!.IsActive!.Value, input.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// The body of DELETE /api/admin/car/vehicle-prices/{id}.
public sealed record VehiclePriceDeleteInput(DateTimeOffset? ExpectedUpdatedAt);

public static class VehiclePriceDeleteValidator
{
    public static ValidationErrors Validate(VehiclePriceDeleteInput? input, out DateTimeOffset? expectedUpdatedAt)
    {
        var errors = new ValidationErrors();
        expectedUpdatedAt = null;

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the price had when you opened it.");
        }
        else
        {
            expectedUpdatedAt = input.ExpectedUpdatedAt;
        }

        return errors;
    }
}
