using System.Text.Json;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Core.Validation;

// Where a page of the admin's quote list stops: the newest-first order is (created at, site, quote number), so the
// cursor holds those three. See ListCursor for the text, which is the consultation list's too.
public sealed record QuoteCursor(DateTimeOffset CreatedAt, Site Site, string QuoteNumber)
{
    public string Encode() => ListCursor.Encode(CreatedAt, Site, QuoteNumber);

    public static bool TryDecode(string? text, out QuoteCursor? cursor)
    {
        cursor = null;
        if (!ListCursor.TryDecode(text, out var createdAt, out var site, out var number))
        {
            return false;
        }

        cursor = new QuoteCursor(createdAt, site, number);
        return true;
    }
}

// The checked parameters of GET /api/admin/quotes.
public sealed record QuoteListQuery(Site? Site, QuoteStatus? Status, string? Search, int Limit, QuoteCursor? Before);

public static class QuoteListQueryValidator
{
    public const int DefaultLimit = ListParameters.DefaultLimit;
    public const int MaxLimit = ListParameters.MaxLimit;

    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is
    // blank counts as absent. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(
        string? site,
        string? status,
        string? q,
        string? limit,
        string? before,
        out QuoteListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        var parsedSite = ListParameters.ParseSite(errors, site);

        QuoteStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (QuoteWorkflow.TryParse(status, out var found))
            {
                parsedStatus = found;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        var search = ListParameters.ParseSearch(errors, q);
        var parsedLimit = ListParameters.ParseLimit(errors, limit);

        QuoteCursor? cursor = null;
        if (!string.IsNullOrWhiteSpace(before) && !QuoteCursor.TryDecode(before, out cursor))
        {
            errors.Add("before", "The cursor is not valid.");
        }

        if (errors.IsValid)
        {
            query = new QuoteListQuery(parsedSite, parsedStatus, search, parsedLimit, cursor);
        }

        return errors;
    }
}

// The body of PATCH /api/admin/{site}/quotes/{quoteNumber}. ExpectedStatus and ExpectedUpdatedAt are what the admin
// saw when they opened the quote (its version): the save lands only while the quote is still that.
public sealed record QuotePatchInput(string? Status, string? ExpectedStatus, DateTimeOffset? ExpectedUpdatedAt);

public sealed record QuotePatch(QuoteStatus Expected, QuoteStatus To, DateTimeOffset ExpectedUpdatedAt);

public static class QuotePatchValidator
{
    public static ValidationErrors Validate(QuotePatchInput? input, out QuotePatch? patch)
    {
        var errors = new ValidationErrors();
        patch = null;

        QuoteStatus expected = default;
        if (input?.ExpectedStatus is null || !QuoteWorkflow.TryParse(input.ExpectedStatus, out expected))
        {
            errors.Add("expectedStatus", "Send the status the quote had when you opened it.");
        }

        if (input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the quote had when you opened it.");
        }

        QuoteStatus to = default;
        if (input?.Status is null || !QuoteWorkflow.TryParse(input.Status, out to))
        {
            errors.Add("status", "Choose a status from the list.");
        }

        if (errors.IsValid)
        {
            patch = new QuotePatch(expected, to, input!.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// A catalog item as the quote builder sees it. Core cannot see the Data entities, so the caller copies the rows.
// Only some items may be put on a quote by hand: the active ones that are not a threshold and not a deposit.
public sealed record BuilderItem(
    Guid Id,
    string Code,
    string Name,
    string Category,
    string UnitLabel,
    decimal Price,
    CatalogUnitType UnitType,
    bool IsActive)
{
    // The one rule for "may be a line": the validator and the builder's list both ask it.
    public bool IsLineable =>
        IsActive
        && UnitType != CatalogUnitType.Threshold
        && !Code.StartsWith("DEPOSIT-", StringComparison.Ordinal);

    public CatalogEntry ToEntry() => new(Id, Code, Name, Price, null, IsActive);
}

// The site's hourly labor rate, kept in core.settings as {"laborRate": 50}. A value that is not a positive number
// of dollars and cents that a numeric(12,2) column holds is no rate at all: a labor line is refused rather than
// priced at a made-up or rounded rate.
public static class LaborRate
{
    public static decimal? FromSettings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("laborRate", out var value)
                || value.ValueKind != JsonValueKind.Number
                || !value.TryGetDecimal(out var rate))
            {
                return null;
            }

            return IsUsable(rate) ? rate : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsUsable(decimal rate) => rate > 0m && rate <= Money.Max && Money.IsCents(rate);

    // The most the settings page saves: a rate of a thousand dollars an hour is already a typing mistake. Reading is
    // wider (IsUsable), so a rate stored some other way is still used.
    public const decimal MaxSetting = 9999.99m;

    // What the settings save accepts: over 0, at most MaxSetting, whole cents. Always a rate IsUsable accepts too.
    public static bool IsAcceptable(decimal rate) => rate > 0m && rate <= MaxSetting && Money.IsCents(rate);
}

// The body of PUT /api/admin/{site}/quotes/{quoteNumber}/lines, and, without the expected fields, of the calculate
// endpoint. A line is a catalog item with a quantity, labor with hours, or purchased equipment (exactly one of the three).
public sealed record QuoteLaborInput(string? Description, decimal? Hours);

// Equipment we buy for the customer: UnitCost is what we pay for one, and the quantity is whole.
public sealed record QuoteEquipmentInput(string? Description, decimal? Quantity, decimal? UnitCost);

// ExistingPanel is only for a catalog line of the media panel: the customer already has it, so it costs nothing.
public sealed record QuoteLineInput(
    string? CatalogItemId,
    decimal? Quantity,
    QuoteLaborInput? Labor,
    bool? ExistingPanel = null,
    QuoteEquipmentInput? Equipment = null);

public sealed record QuoteLinesInput(
    string? ExpectedStatus,
    DateTimeOffset? ExpectedUpdatedAt,
    decimal? DiscountPercent,
    List<QuoteLineInput?>? Lines);

// A checked set of lines. The expected fields are null when the caller did not ask for them (a calculation).
public sealed record QuoteLinesRequest(
    QuoteStatus? ExpectedStatus,
    DateTimeOffset? ExpectedUpdatedAt,
    decimal DiscountPercent,
    IReadOnlyList<CustomLine> Lines);

public static class QuoteLinesValidator
{
    public const int MaxLines = 100;
    public const int MaxDescriptionLength = 200;
    public const decimal MaxQuantity = 9999.99m;
    public const decimal MaxEquipmentQuantity = 9999m;

    public const string NoLaborRate = "The labor rate is not set.";
    public const string OneKindOfLine = "Send one of these for each line: a catalog item with a quantity, labor with hours, or equipment with a cost.";
    public const string EquipmentRefusal = "Purchased equipment is only for lan quotes.";
    public const string ExistingPanelRefusal = "Only a media panel can be marked as one the customer already has.";

    // catalog is every item of the quote's own site, by id (never another site's), and laborRate the site's rate
    // (null when it has none). requireVersion is true for a save, which must say which version it is replacing.
    // allowEquipment is false for a site that does not sell purchased equipment (car): an equipment line is refused there.
    public static ValidationErrors Validate(
        QuoteLinesInput? input,
        IReadOnlyDictionary<Guid, BuilderItem> catalog,
        decimal? laborRate,
        bool requireVersion,
        bool allowEquipment,
        out QuoteLinesRequest? request)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var errors = new ValidationErrors();
        request = null;

        QuoteStatus? expected = null;
        if (input?.ExpectedStatus is { } text)
        {
            if (QuoteWorkflow.TryParse(text, out var parsed))
            {
                expected = parsed;
            }
            else
            {
                errors.Add("expectedStatus", "Send the status the quote had when you opened it.");
            }
        }
        else if (requireVersion)
        {
            errors.Add("expectedStatus", "Send the status the quote had when you opened it.");
        }

        if (requireVersion && input?.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the quote had when you opened it.");
        }

        var discount = 0m;
        if (input?.DiscountPercent is not { } sent)
        {
            errors.Add("discountPercent", "Send the discount, 0 for none.");
        }
        else if (sent is < 0m or > 100m || !Money.IsCents(sent))
        {
            errors.Add("discountPercent", "The discount must be from 0 to 100 percent, with at most 2 decimals.");
        }
        else
        {
            discount = sent;
        }

        var lines = new List<CustomLine>();
        if (input?.Lines is null)
        {
            errors.Add("lines", "Send the lines (an empty list for none).");
        }
        else if (input.Lines.Count > MaxLines)
        {
            errors.Add("lines", $"A quote has at most {MaxLines} lines.");
        }
        else
        {
            for (var i = 0; i < input.Lines.Count; i++)
            {
                if (CheckLine(errors, $"lines[{i}]", input.Lines[i], catalog, laborRate, allowEquipment) is { } line)
                {
                    lines.Add(line);
                }
            }
        }

        if (errors.IsValid)
        {
            request = new QuoteLinesRequest(expected, input!.ExpectedUpdatedAt, discount, lines);
        }

        return errors;
    }

    private static CustomLine? CheckLine(
        ValidationErrors errors,
        string path,
        QuoteLineInput? line,
        IReadOnlyDictionary<Guid, BuilderItem> catalog,
        decimal? laborRate,
        bool allowEquipment)
    {
        if (line is null)
        {
            errors.Add(path, OneKindOfLine);
            return null;
        }

        var isCatalog = line.CatalogItemId is not null || line.Quantity is not null;
        var kinds = (isCatalog ? 1 : 0) + (line.Labor is not null ? 1 : 0) + (line.Equipment is not null ? 1 : 0);
        if (kinds != 1)
        {
            errors.Add(path, OneKindOfLine);
            return null;
        }

        if (line.Equipment is not null)
        {
            return CheckEquipmentLine(errors, path, line, allowEquipment);
        }

        return isCatalog ? CheckCatalogLine(errors, path, line, catalog) : CheckLaborLine(errors, path, line, laborRate);
    }

    private static CustomLine? CheckEquipmentLine(ValidationErrors errors, string path, QuoteLineInput line, bool allowEquipment)
    {
        if (!allowEquipment)
        {
            errors.Add($"{path}.equipment", EquipmentRefusal);
            return null;
        }

        var equipment = line.Equipment!;
        if (line.ExistingPanel == true)
        {
            errors.Add($"{path}.existingPanel", ExistingPanelRefusal);
        }

        var description = FieldRules.RequiredLine(errors, $"{path}.equipment.description", equipment.Description, MaxDescriptionLength, "The description");

        decimal? quantity = null;
        if (equipment.Quantity is not { } sentQuantity)
        {
            errors.Add($"{path}.equipment.quantity", "The quantity is required.");
        }
        else if (sentQuantity < 1m || sentQuantity > MaxEquipmentQuantity || sentQuantity != decimal.Truncate(sentQuantity))
        {
            errors.Add($"{path}.equipment.quantity", "The quantity must be a whole number from 1 to 9999.");
        }
        else
        {
            quantity = sentQuantity;
        }

        decimal? cost = null;
        if (equipment.UnitCost is not { } sentCost)
        {
            errors.Add($"{path}.equipment.unitCost", "The cost for one is required.");
        }
        else if (sentCost <= 0m || sentCost > Money.Max || !Money.IsCents(sentCost))
        {
            errors.Add($"{path}.equipment.unitCost", "The cost for one must be over 0 and at most 9999999999.99, with at most 2 decimals.");
        }
        else
        {
            cost = sentCost;
        }

        return description is not null && quantity is { } count && cost is { } paid
            ? new CustomEquipmentLine(description, count, paid)
            : null;
    }

    private static CustomLine? CheckCatalogLine(
        ValidationErrors errors,
        string path,
        QuoteLineInput line,
        IReadOnlyDictionary<Guid, BuilderItem> catalog)
    {
        BuilderItem? item = null;
        if (line.CatalogItemId is null
            || !Guid.TryParseExact(line.CatalogItemId, "D", out var id)
            || id == Guid.Empty)
        {
            errors.Add($"{path}.catalogItemId", "Choose a catalog item.");
        }
        else if (!catalog.TryGetValue(id, out item))
        {
            errors.Add($"{path}.catalogItemId", "That catalog item does not exist.");
        }
        else if (!item.IsLineable)
        {
            errors.Add($"{path}.catalogItemId", "That catalog item can't be put on a quote.");
        }

        var existing = line.ExistingPanel == true;
        if (existing && item is not null && !PriceCodes.CanBeExistingPanel(item.Code))
        {
            errors.Add($"{path}.existingPanel", ExistingPanelRefusal);
        }

        var quantity = Amount(errors, $"{path}.quantity", line.Quantity, "The quantity");
        return item is { IsLineable: true } && quantity is { } count ? new CustomCatalogLine(item.ToEntry(), count, existing) : null;
    }

    private static CustomLine? CheckLaborLine(ValidationErrors errors, string path, QuoteLineInput line, decimal? laborRate)
    {
        var labor = line.Labor!;
        if (line.ExistingPanel == true)
        {
            errors.Add($"{path}.existingPanel", ExistingPanelRefusal);
        }

        var description = FieldRules.RequiredLine(errors, $"{path}.labor.description", labor.Description, MaxDescriptionLength, "The description");
        var hours = Amount(errors, $"{path}.labor.hours", labor.Hours, "The hours");
        if (laborRate is not { } rate || !LaborRate.IsUsable(rate))
        {
            errors.Add($"{path}.labor", NoLaborRate);
            return null;
        }

        return description is not null && hours is { } worked ? new CustomLaborLine(description, worked) : null;
    }

    // Over zero, at most 9999.99, at most 2 decimals.
    private static decimal? Amount(ValidationErrors errors, string path, decimal? value, string label)
    {
        if (value is not { } amount)
        {
            errors.Add(path, $"{label} is required.");
            return null;
        }

        if (amount <= 0m || amount > MaxQuantity || !Money.IsCents(amount))
        {
            errors.Add(path, $"{label} must be over 0 and at most 9999.99, with at most 2 decimals.");
            return null;
        }

        return amount;
    }
}
