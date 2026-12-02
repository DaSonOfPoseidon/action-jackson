using System.Globalization;
using System.Text.RegularExpressions;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Validation;

// The rules of the admin's catalog editor that more than one place needs, in one copy: which items the public quote cannot
// do without, the sentences that say so, and the limits of a field.
public static partial class CatalogRules
{
    public const int MaxCodeLength = 40;
    public const int MaxNameLength = 200;
    public const int MaxCategoryLength = 100;
    public const int MaxUnitLabelLength = 50;
    public const int MaxDescriptionLength = 2000;
    public const int MaxUrlLength = 2000;
    public const int MaxSortOrder = 9999;
    public const int MaxComponents = 50;

    // The most a price, a threshold or a material cost may be. The column holds far more (numeric(12,2)), but a public quote
    // adds up to about 250 priced units, so a price of 41 million could overflow the quote's total and turn every customer's
    // quote into a 500. A million is more than any one item costs.
    public const decimal MaxMoney = 1_000_000m;

    // numeric(6,2) for the labor hours, and the quantity of a part (numeric(10,2) holds more; the quote builder's limit is the same).
    public const decimal MaxHours = 9999.99m;
    public const decimal MaxQuantity = 9999.99m;

    // A new code never starts like a deposit item: DEPOSIT-* items are the quote's own and never lines of a quote.
    public const string DepositPrefix = "DEPOSIT-";

    // What the editor says when it refuses a change to an item the public quote needs.
    public const string ProtectedReason =
        "The public quote needs this item. You can change its price, but not turn it off, delete it or change its code or unit type.";

    public const string ProtectedTurnOff = "The public quote needs this item. Change its price instead of turning it off.";
    public const string ProtectedDelete = "The public quote needs this item, so it can't be deleted. Change its price instead.";
    public const string ProtectedCode = "The public quote needs this item, so its code can't be changed.";
    public const string ProtectedUnitType = "The public quote needs this item, so its unit type can't be changed.";
    public const string SeededDelete = "This item came with the site. Turn it off instead.";
    public const string CodeFixed = "The code can't be changed once the item exists.";

    // The unit types an item may be given by hand. Threshold is the one deposit item's own and is never chosen.
    public static IReadOnlyList<CatalogUnitType> EditableUnitTypes { get; } =
        [CatalogUnitType.PerFoot, CatalogUnitType.PerRun, CatalogUnitType.PerUnit, CatalogUnitType.FlatFee];

    // The public quote prices every code in PriceCodes: it cannot be turned off, deleted, renamed (the code) or given another
    // unit type, or every customer's quote is a 503.
    public static bool IsProtected(string code) => PriceCodes.All.Contains(code, StringComparer.Ordinal);

    public static bool IsValidCode(string? code) =>
        code is not null && NewCode().IsMatch(code) && !code.StartsWith(DepositPrefix, StringComparison.Ordinal);

    // The unit type as its name, exactly: never a number, a case variant or a list.
    public static bool TryParseUnitType(string? text, IReadOnlyList<CatalogUnitType> allowed, out CatalogUnitType unitType)
    {
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate.ToString(), text, StringComparison.Ordinal))
            {
                unitType = candidate;
                return true;
            }
        }

        unitType = default;
        return false;
    }

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9-]{1,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NewCode();
}

public enum CatalogActiveFilter
{
    All,
    On,
    Off,
}

// The checked parameters of GET /api/admin/{site}/catalog.
public sealed record CatalogListQuery(string? Search, CatalogActiveFilter Active, string? Category);

public static class CatalogListQueryValidator
{
    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is blank counts as
    // absent. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(string? q, string? active, string? category, out CatalogListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var search = ListParameters.ParseSearch(errors, q);

        var filter = CatalogActiveFilter.All;
        if (!string.IsNullOrWhiteSpace(active))
        {
            filter = active switch
            {
                "all" => CatalogActiveFilter.All,
                "on" => CatalogActiveFilter.On,
                "off" => CatalogActiveFilter.Off,
                _ => AddActiveError(errors),
            };
        }

        string? chosen = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            chosen = category.Trim();
            if (chosen.Length > CatalogRules.MaxCategoryLength)
            {
                errors.Add("category", $"The category must be at most {CatalogRules.MaxCategoryLength} characters.");
            }
            else if (!FieldRules.IsSingleLine(chosen))
            {
                errors.Add("category", "The category has characters that are not allowed.");
            }
        }

        if (errors.IsValid)
        {
            query = new CatalogListQuery(search, filter, chosen);
        }

        return errors;
    }

    private static CatalogActiveFilter AddActiveError(ValidationErrors errors)
    {
        errors.Add("active", "Choose all, on or off.");
        return CatalogActiveFilter.All;
    }
}

// The body of POST /api/admin/{site}/catalog and PUT /api/admin/{site}/catalog/{id}: every editable field. The code is
// sent when an item is made and never changes (a PUT that names another is refused by the handler). A nullable field that is
// null or absent is cleared. ExpectedUpdatedAt is the item's version, for the PUT.
public sealed record CatalogItemInput(
    string? Code,
    string? Name,
    string? Description,
    string? Category,
    string? UnitType,
    string? UnitLabel,
    decimal? Price,
    decimal? ThresholdAmount,
    decimal? MaterialCost,
    string? CostUnitType,
    decimal? LaborHours,
    string? PurchaseUrl,
    int? SortOrder,
    DateTimeOffset? ExpectedUpdatedAt);

// The checked fields of an item (everything but its code, its state and its parts).
public sealed record CatalogFields(
    string Name,
    string Description,
    string Category,
    CatalogUnitType UnitType,
    string UnitLabel,
    decimal Price,
    decimal? ThresholdAmount,
    decimal? MaterialCost,
    CatalogUnitType? CostUnitType,
    decimal? LaborHours,
    string? PurchaseUrl,
    int SortOrder);

public sealed record CatalogCreateRequest(string Code, CatalogFields Fields);

// Code is what the body said (null when it said nothing); the handler refuses a code that is not the item's own.
public sealed record CatalogUpdateRequest(string? Code, CatalogFields Fields, DateTimeOffset ExpectedUpdatedAt);

public static class CatalogCreateValidator
{
    public static ValidationErrors Validate(CatalogItemInput? input, out CatalogCreateRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;

        if (!CatalogRules.IsValidCode(input?.Code))
        {
            errors.Add(
                "code",
                $"The code is 2 to {CatalogRules.MaxCodeLength} capital letters, digits and hyphens, starting with a letter or digit, and not starting with {CatalogRules.DepositPrefix}.");
        }

        var fields = CatalogFieldsValidator.Validate(errors, input, allowThreshold: false);
        if (errors.IsValid)
        {
            request = new CatalogCreateRequest(input!.Code!, fields!);
        }

        return errors;
    }
}

public static class CatalogUpdateValidator
{
    // currentUnitType is the item's own: only an item that is a threshold already may stay one.
    public static ValidationErrors Validate(CatalogItemInput? input, CatalogUnitType currentUnitType, out CatalogUpdateRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the item had when you opened it.");
        }

        var fields = CatalogFieldsValidator.Validate(errors, input, allowThreshold: currentUnitType == CatalogUnitType.Threshold);
        if (errors.IsValid)
        {
            request = new CatalogUpdateRequest(input!.Code, fields!, input.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

internal static class CatalogFieldsValidator
{
    // Adds to errors and returns the fields, or null when there is an error.
    public static CatalogFields? Validate(ValidationErrors errors, CatalogItemInput? input, bool allowThreshold)
    {
        var before = errors.Keys.Count;

        var name = FieldRules.RequiredLine(errors, "name", input?.Name, CatalogRules.MaxNameLength, "The name");
        var description = FieldRules.OptionalText(errors, "description", input?.Description, CatalogRules.MaxDescriptionLength, "The description");
        var category = FieldRules.RequiredLine(errors, "category", input?.Category, CatalogRules.MaxCategoryLength, "The category");
        var unitLabel = FieldRules.OptionalLine(errors, "unitLabel", input?.UnitLabel, CatalogRules.MaxUnitLabelLength, "The unit label");

        IReadOnlyList<CatalogUnitType> allowed = allowThreshold ? [.. CatalogRules.EditableUnitTypes, CatalogUnitType.Threshold] : CatalogRules.EditableUnitTypes;
        CatalogUnitType unitType = default;
        var unitTypeOk = CatalogRules.TryParseUnitType(input?.UnitType, allowed, out unitType);
        if (!unitTypeOk)
        {
            errors.Add("unitType", "Choose a unit type from the list.");
        }

        CatalogUnitType? costUnitType = null;
        if (input?.CostUnitType is { } costText)
        {
            if (CatalogRules.TryParseUnitType(costText, CatalogRules.EditableUnitTypes, out var parsedCost))
            {
                costUnitType = parsedCost;
            }
            else
            {
                errors.Add("costUnitType", "Choose a unit type from the list, or none.");
            }
        }

        var price = Amount(errors, "price", input?.Price, "The price", required: true);

        // A threshold amount belongs to a threshold item (the deposit item's own) and to no other.
        decimal? threshold = null;
        if (unitTypeOk && unitType == CatalogUnitType.Threshold)
        {
            threshold = Amount(errors, "thresholdAmount", input?.ThresholdAmount, "The threshold amount", required: true);
        }
        else if (unitTypeOk && input?.ThresholdAmount is not null)
        {
            errors.Add("thresholdAmount", "Only a threshold item has a threshold amount.");
        }

        var material = Amount(errors, "materialCost", input?.MaterialCost, "The material cost", required: false);

        decimal? hours = null;
        if (input?.LaborHours is { } sentHours)
        {
            if (sentHours < 0m || sentHours > CatalogRules.MaxHours || !Money.IsCents(sentHours))
            {
                errors.Add("laborHours", "The labor hours must be from 0 to 9999.99, with at most 2 decimals.");
            }
            else
            {
                hours = sentHours;
            }
        }

        var url = Url(errors, input?.PurchaseUrl);

        var sort = 0;
        if (input?.SortOrder is not { } sentSort)
        {
            errors.Add("sortOrder", "Send the sort order, 0 for none.");
        }
        else if (sentSort < 0 || sentSort > CatalogRules.MaxSortOrder)
        {
            errors.Add("sortOrder", $"The sort order must be from 0 to {CatalogRules.MaxSortOrder}.");
        }
        else
        {
            sort = sentSort;
        }

        if (errors.Keys.Count > before || name is null || category is null || price is not { } amount)
        {
            return null;
        }

        return new CatalogFields(
            name,
            description ?? "",
            category,
            unitType,
            unitLabel ?? "",
            amount,
            threshold,
            material,
            costUnitType,
            hours,
            url,
            sort);
    }

    // 0 to MaxMoney, whole cents. A missing value is an error only when it is required.
    private static decimal? Amount(ValidationErrors errors, string path, decimal? value, string label, bool required)
    {
        if (value is not { } amount)
        {
            if (required)
            {
                errors.Add(path, $"{label} is required.");
            }

            return null;
        }

        if (amount < 0m || amount > CatalogRules.MaxMoney || !Money.IsCents(amount))
        {
            errors.Add(path, $"{label} must be from 0 to {CatalogRules.MaxMoney.ToString("0.00", CultureInfo.InvariantCulture)}, with at most 2 decimals.");
            return null;
        }

        return amount;
    }

    // Optional: an absolute http or https address on one line. It is shown as a link in the admin, so no other scheme.
    private static string? Url(ValidationErrors errors, string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > CatalogRules.MaxUrlLength)
        {
            errors.Add("purchaseUrl", $"The purchase link must be at most {CatalogRules.MaxUrlLength} characters.");
            return null;
        }

        if (!FieldRules.IsSingleLine(text)
            || text.Any(char.IsWhiteSpace)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            errors.Add("purchaseUrl", "The purchase link must be a web address starting with http:// or https://.");
            return null;
        }

        return text;
    }
}

// The body of PATCH /api/admin/{site}/catalog/{id}/active.
public sealed record CatalogActiveInput(bool? IsActive, DateTimeOffset? ExpectedUpdatedAt);

public sealed record CatalogActiveRequest(bool IsActive, DateTimeOffset ExpectedUpdatedAt);

public static class CatalogActiveValidator
{
    public static ValidationErrors Validate(CatalogActiveInput? input, out CatalogActiveRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;

        if (input?.IsActive is null)
        {
            errors.Add("isActive", "Send true to turn the item on or false to turn it off.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the item had when you opened it.");
        }

        if (errors.IsValid)
        {
            request = new CatalogActiveRequest(input!.IsActive!.Value, input.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// The body of DELETE /api/admin/{site}/catalog/{id}.
public sealed record CatalogDeleteInput(DateTimeOffset? ExpectedUpdatedAt);

public static class CatalogDeleteValidator
{
    public static ValidationErrors Validate(CatalogDeleteInput? input, out DateTimeOffset? expectedUpdatedAt)
    {
        var errors = new ValidationErrors();
        expectedUpdatedAt = null;

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the item had when you opened it.");
        }
        else
        {
            expectedUpdatedAt = input.ExpectedUpdatedAt;
        }

        return errors;
    }
}

// The body of PUT /api/admin/{site}/catalog/{id}/components: the whole parts list (bill of materials) of one item.
public sealed record CatalogComponentInput(string? ComponentId, decimal? Quantity);

public sealed record CatalogComponentsInput(List<CatalogComponentInput?>? Components, DateTimeOffset? ExpectedUpdatedAt);

public sealed record CatalogComponentLine(Guid ComponentId, decimal Quantity);

public sealed record CatalogComponentsRequest(IReadOnlyList<CatalogComponentLine> Components, DateTimeOffset ExpectedUpdatedAt);

// What the parts of items need from each other. Items are the graph's nodes and "needs" its edges.
public static class CatalogGraph
{
    // True when `target` is `start` or can be reached from it by following edges (what each item needs). The search keeps what
    // it has seen, so a loop in the data ends it.
    public static bool Reaches(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> edges, Guid start, Guid target)
    {
        ArgumentNullException.ThrowIfNull(edges);
        var seen = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(start);
        while (pending.TryPop(out var item))
        {
            if (item == target)
            {
                return true;
            }

            if (!seen.Add(item) || !edges.TryGetValue(item, out var needs))
            {
                continue;
            }

            foreach (var next in needs)
            {
                pending.Push(next);
            }
        }

        return false;
    }
}

public static class CatalogComponentsValidator
{
    public const string LoopSentence = "That item already needs this one, directly or through other items, so it can't be one of its parts.";

    // siteItems: the ids of every item of the item's own site (never another site's). edges: what every item of the site needs
    // EXCEPT the item being saved, whose list this replaces. The caller reads both after taking the site's parts-list lock, so
    // two saves cannot each pass against the other's old list.
    public static ValidationErrors Validate(
        CatalogComponentsInput? input,
        Guid parentId,
        IReadOnlySet<Guid> siteItems,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> edges,
        out CatalogComponentsRequest? request)
    {
        ArgumentNullException.ThrowIfNull(siteItems);
        ArgumentNullException.ThrowIfNull(edges);
        var errors = new ValidationErrors();
        request = null;

        var lines = new List<CatalogComponentLine>();
        if (input?.Components is null)
        {
            errors.Add("components", "Send the parts (an empty list for none).");
        }
        else if (input.Components.Count > CatalogRules.MaxComponents)
        {
            errors.Add("components", $"An item has at most {CatalogRules.MaxComponents} parts.");
        }
        else
        {
            var seen = new HashSet<Guid>();
            for (var i = 0; i < input.Components.Count; i++)
            {
                var path = $"components[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (CheckLine(errors, path, input.Components[i], parentId, siteItems, edges, seen) is { } line)
                {
                    lines.Add(line);
                }
            }
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the item had when you opened it.");
        }

        if (errors.IsValid)
        {
            request = new CatalogComponentsRequest(lines, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }

    private static CatalogComponentLine? CheckLine(
        ValidationErrors errors,
        string path,
        CatalogComponentInput? line,
        Guid parentId,
        IReadOnlySet<Guid> siteItems,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> edges,
        HashSet<Guid> seen)
    {
        if (line is null)
        {
            errors.Add(path, "Send an item with a quantity.");
            return null;
        }

        var idOk = false;
        Guid id = default;
        if (line.ComponentId is null || !Guid.TryParseExact(line.ComponentId, "D", out id) || id == Guid.Empty)
        {
            errors.Add($"{path}.componentId", "Choose an item.");
        }
        else if (id == parentId)
        {
            errors.Add($"{path}.componentId", "An item can't be one of its own parts.");
        }
        else if (!siteItems.Contains(id))
        {
            errors.Add($"{path}.componentId", "That item does not exist.");
        }
        else if (!seen.Add(id))
        {
            errors.Add($"{path}.componentId", "Each part can be listed once.");
        }
        else if (CatalogGraph.Reaches(edges, id, parentId))
        {
            errors.Add($"{path}.componentId", LoopSentence);
        }
        else
        {
            idOk = true;
        }

        decimal quantity = 0m;
        var quantityOk = false;
        if (line.Quantity is not { } sent)
        {
            errors.Add($"{path}.quantity", "The quantity is required.");
        }
        else if (sent <= 0m || sent > CatalogRules.MaxQuantity || !Money.IsCents(sent))
        {
            errors.Add($"{path}.quantity", "The quantity must be over 0 and at most 9999.99, with at most 2 decimals.");
        }
        else
        {
            quantity = sent;
            quantityOk = true;
        }

        return idOk && quantityOk ? new CatalogComponentLine(id, quantity) : null;
    }
}
