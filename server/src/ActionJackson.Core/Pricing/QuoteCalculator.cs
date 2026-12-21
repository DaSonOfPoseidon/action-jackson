namespace ActionJackson.Core.Pricing;

// What a customer picked for a drops-only quote. Runs maps a run type of the contract ("cat6") to a count.
public sealed record DropsOnlySelection(
    IReadOnlyDictionary<string, int> Runs,
    int ApMounts,
    int EthernetRelocations,
    string? Centralization,
    bool HasExistingPanel)
{
    // From the request's own shape: a missing count is 0. The input is expected to be checked already.
    public static DropsOnlySelection From(
        Validation.RunsInput? runs,
        Validation.ServicesInput? services,
        string? centralization,
        bool? hasExistingPanel) =>
        new(
            PriceCodes.RunTypes.ToDictionary(runType => runType, runType => runs?.Count(runType) ?? 0, StringComparer.Ordinal),
            services?.ApMounts ?? 0,
            services?.EthernetRelocations ?? 0,
            centralization,
            hasExistingPanel ?? false);
}

public sealed record CalculatedLine(
    string Code,
    Guid CatalogItemId,
    string Description,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

public sealed record QuoteCalculation(IReadOnlyList<CalculatedLine> Lines, decimal Subtotal, decimal Total, decimal Deposit);

// A line an admin asks for when pricing a quote by hand: a catalog item (at its current price) and a quantity, or
// labor (a description and the hours, at the site's rate), or purchased equipment (a description, a whole quantity and
// what we pay for one). The quantities are checked already.
public abstract record CustomLine;

// ExistingPanel is for a panel the customer already has: it is listed at no charge, as on the public quote. Only an item
// PriceCodes.CanBeExistingPanel accepts may carry it.
public sealed record CustomCatalogLine(CatalogEntry Item, decimal Quantity, bool ExistingPanel = false) : CustomLine;

public sealed record CustomLaborLine(string Description, decimal Hours) : CustomLine;

// Equipment we buy for the customer: UnitCost is what we pay for one. The customer's price has the acquisition and stocking
// fee inside it (QuoteCalculator.EquipmentFeePercent). The quantity is whole, which keeps quantity x price exact.
public sealed record CustomEquipmentLine(string Description, decimal Quantity, decimal UnitCost) : CustomLine;

// A priced line, as it is stored: a labor line has no catalog item, its hours are its quantity, and its unit price is
// the rate, and an equipment line keeps what we paid for one in UnitCost (null on every other line).
public sealed record CustomCalculatedLine(
    Guid? CatalogItemId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool IsLabor,
    decimal? LaborHours,
    decimal? UnitCost = null);

public sealed record CustomQuoteCalculation(
    IReadOnlyList<CustomCalculatedLine> Lines,
    decimal DiscountPercent,
    decimal Subtotal,
    decimal Total,
    decimal Deposit);

// A line or the subtotal is more than a numeric(12,2) column holds.
public sealed class QuoteAmountTooLargeException() : Exception("A quote amount is too large.");

// The only price calculation in the repo. The public quote endpoints and the admin (a later unit) both call
// it; a second implementation is how the legacy API's two calculators drifted apart.
//
// Money is decimal, and a line is quantity x price, exact because prices are cents and quantities are whole.
// The total is rounded once, to cents, away from zero (Money.Round, the one rounding of every calculation here).
public static class QuoteCalculator
{
    // The acquisition and stocking fee on equipment we buy for a customer, in percent (the lan FAQs promise it). It is inside the
    // line's price, never a line of its own, and only the admin's builder has it.
    public const decimal EquipmentFeePercent = 10m;

    // Drops-only: a line for each selected option, the subtotal as their sum, the total after the discount,
    // and the deposit when the total is over the threshold (a total exactly at it owes none).
    // discountPercent is 0 to 100. The public API always passes 0; the admin may pass more.
    // Throws PricingUnavailableException for an option or deposit the catalog cannot price.
    public static QuoteCalculation Calculate(PriceBook book, DropsOnlySelection selection, decimal discountPercent = 0m)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(selection);
        if (discountPercent is < 0m or > 100m)
        {
            throw new ArgumentOutOfRangeException(nameof(discountPercent), discountPercent, "The discount is 0 to 100 percent.");
        }

        foreach (var runType in selection.Runs.Keys)
        {
            PriceCodes.RunCode(runType);
        }

        var lines = new List<CalculatedLine>();
        foreach (var runType in PriceCodes.RunTypes)
        {
            AddLine(lines, book, PriceCodes.RunCode(runType), selection.Runs.GetValueOrDefault(runType), existing: false);
        }

        AddLine(lines, book, PriceCodes.ApMount, selection.ApMounts, existing: false);
        AddLine(lines, book, PriceCodes.EthernetRelocation, selection.EthernetRelocations, existing: false);

        // A media panel the customer already has is still listed, at no charge.
        if (selection.Centralization is { } centralization)
        {
            var code = PriceCodes.CentralizationCode(centralization);
            AddLine(lines, book, code, 1, existing: PriceCodes.CanBeExistingPanel(code) && selection.HasExistingPanel);
        }

        var subtotal = lines.Sum(line => line.LineTotal);
        var total = Discounted(subtotal, discountPercent);
        return new QuoteCalculation(lines, subtotal, total, DropsDepositFor(book, total));
    }

    // Lines of an existing quote that an admin priced by hand: catalog items at their current price and labor at the
    // site's rate, in the order given. Each line is rounded once (quantity x unit price, to cents), the subtotal is the
    // exact sum of the line totals, and the total is the subtotal less the discount, rounded once. The deposit is the
    // kind's, from the same book the public path uses. Money.Round is the only rounding.
    // Throws ArgumentOutOfRangeException for a discount outside 0 to 100 and ArgumentException for a kind that is not
    // one of QuoteKinds.Priceable. A labor line without a rate is an InvalidOperationException (the caller checks first).
    // A catalog line marked ExistingPanel is priced at 0 (see PriceCodes.CanBeExistingPanel; another item is an
    // ArgumentException). An equipment line is priced at its cost plus EquipmentFeePercent, rounded once to the unit price.
    // Throws PricingUnavailableException when the kind's deposit item is missing, and QuoteAmountTooLargeException when
    // a line or the subtotal does not fit a numeric(12,2) column.
    public static CustomQuoteCalculation CalculateCustom(
        PriceBook book,
        string kind,
        IReadOnlyList<CustomLine> lines,
        decimal discountPercent,
        decimal? laborRate)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(lines);
        if (discountPercent is < 0m or > 100m)
        {
            throw new ArgumentOutOfRangeException(nameof(discountPercent), discountPercent, "The discount is 0 to 100 percent.");
        }

        if (!QuoteKinds.Priceable.Contains(kind))
        {
            throw new ArgumentException($"'{kind}' is not a quote kind", nameof(kind));
        }

        var calculated = new List<CustomCalculatedLine>(lines.Count);
        var subtotal = 0m;
        foreach (var line in lines)
        {
            var next = line switch
            {
                CustomCatalogLine { ExistingPanel: true, Item: var panel } when !PriceCodes.CanBeExistingPanel(panel.Code) =>
                    throw new ArgumentException($"'{panel.Code}' cannot be an existing panel.", nameof(lines)),
                CustomCatalogLine { ExistingPanel: true } catalog => new CustomCalculatedLine(
                    catalog.Item.Id,
                    ExistingPanelDescription(catalog.Item.Name),
                    catalog.Quantity,
                    0m,
                    0m,
                    IsLabor: false,
                    LaborHours: null),
                CustomCatalogLine catalog => new CustomCalculatedLine(
                    catalog.Item.Id,
                    catalog.Item.Name,
                    catalog.Quantity,
                    catalog.Item.Price,
                    Money.Round(catalog.Quantity * catalog.Item.Price),
                    IsLabor: false,
                    LaborHours: null),
                CustomLaborLine labor => new CustomCalculatedLine(
                    null,
                    labor.Description,
                    labor.Hours,
                    laborRate ?? throw new InvalidOperationException("The labor rate is not set."),
                    Money.Round(labor.Hours * laborRate.Value),
                    IsLabor: true,
                    LaborHours: labor.Hours),

                // One unit price with the fee inside, rounded once; the line total is then exact (the quantity is whole).
                CustomEquipmentLine equipment => EquipmentLine(equipment),
                _ => throw new ArgumentException("Unknown line type.", nameof(lines)),
            };

            if (next.LineTotal > Money.Max)
            {
                throw new QuoteAmountTooLargeException();
            }

            subtotal += next.LineTotal;
            if (subtotal > Money.Max)
            {
                throw new QuoteAmountTooLargeException();
            }

            calculated.Add(next);
        }

        var total = Discounted(subtotal, discountPercent);
        var deposit = kind switch
        {
            QuoteKinds.DropsOnly => DropsDepositFor(book, total),

            // A car quote owes no deposit: the site has no deposit items, and nothing may be refused for that.
            QuoteKinds.CarInstall => 0m,
            _ => (book.WholeHomeDeposit ?? throw new PricingUnavailableException(PriceCodes.DepositWhole)).Price,
        };
        return new CustomQuoteCalculation(calculated, discountPercent, subtotal, total, deposit);
    }

    // Whole-home: no lines, and a total of zero ON PURPOSE. The scope is priced by hand after a survey, and
    // the admin adds the lines later; the customer owes only the whole-home deposit. A caller must not read
    // the zero as "free". Throws PricingUnavailableException without the deposit item: it never defaults to 0.
    public static QuoteCalculation CalculateWholeHome(PriceBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        var deposit = book.WholeHomeDeposit ?? throw new PricingUnavailableException(PriceCodes.DepositWhole);
        return new QuoteCalculation([], 0m, 0m, deposit.Price);
    }

    // A stored line is a panel the customer already has when it is for the media panel and costs nothing: how a quote
    // saved by the public form (or by the builder) says so, since the quote lines have no column for it.
    public static bool IsExistingPanelLine(string? code, decimal unitPrice) =>
        code is not null && PriceCodes.CanBeExistingPanel(code) && unitPrice == 0m;

    // What the fee on an equipment line came to: its total less quantity x cost. Computed on read, never stored.
    public static decimal EquipmentFee(decimal quantity, decimal unitCost, decimal lineTotal) => lineTotal - quantity * unitCost;

    // Null for every line but equipment.
    public static decimal? EquipmentFee(CustomCalculatedLine line) =>
        line.UnitCost is { } cost ? EquipmentFee(line.Quantity, cost, line.LineTotal) : null;

    private static CustomCalculatedLine EquipmentLine(CustomEquipmentLine equipment)
    {
        var unitPrice = Money.Round(equipment.UnitCost * (100m + EquipmentFeePercent) / 100m);
        return new CustomCalculatedLine(
            null,
            equipment.Description,
            equipment.Quantity,
            unitPrice,
            equipment.Quantity * unitPrice,
            IsLabor: false,
            LaborHours: null,
            UnitCost: equipment.UnitCost);
    }

    private static string ExistingPanelDescription(string name) => $"{name} (existing panel)";

    // The subtotal less the discount, rounded once.
    private static decimal Discounted(decimal subtotal, decimal discountPercent) =>
        Money.Round(subtotal * (100m - discountPercent) / 100m);

    // The drops-only deposit: owed when the total is over the threshold (a total exactly at it owes none).
    private static decimal DropsDepositFor(PriceBook book, decimal total)
    {
        var deposit = book.DropsDeposit ?? throw new PricingUnavailableException(PriceCodes.DepositDrops);
        return total > deposit.Threshold ? deposit.Amount : 0m;
    }

    private static void AddLine(List<CalculatedLine> lines, PriceBook book, string code, int quantity, bool existing)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        if (quantity == 0)
        {
            return;
        }

        var item = book.Require(code);
        var unitPrice = existing ? 0m : item.Price;
        var description = existing ? ExistingPanelDescription(item.Name) : item.Name;
        lines.Add(new CalculatedLine(code, item.Id, description, quantity, unitPrice, quantity * unitPrice));
    }
}
