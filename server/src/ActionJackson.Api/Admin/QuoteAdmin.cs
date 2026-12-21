using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find a quote and see where it stands, never its lines or its details. Priced is
// false for a quote with no lines (a whole-home quote waiting for its survey), whose total of 0 is not a price.
public sealed record QuoteListItem(
    string Site,
    string QuoteNumber,
    string Status,
    string Kind,
    string CustomerName,
    decimal Total,
    decimal Deposit,
    bool Priced,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record QuotePage(IReadOnlyList<QuoteListItem> Items, string? Next);

public sealed record QuoteCustomerView(string Name, string Email, string? Phone);

public sealed record QuoteLineView(
    Guid Id,
    Guid? CatalogItemId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool IsLabor,
    decimal? LaborHours,
    bool ExistingPanel,
    decimal? UnitCost,
    decimal? Fee);

public sealed record QuoteAppointmentView(Guid Id, DateTimeOffset StartsAt, string Status);

// What the customer sent with the quote, as the form's labels. Never the address it came from or its browser.
public sealed record QuoteAddressView(string? Street, string? City, string? State, string? Zip);

public sealed record QuoteHomeView(
    string? HomeAge,
    int? Stories,
    string? AtticAccess,
    bool? HasMediaPanel,
    string? MediaPanelLocation,
    bool? HasCrawlspaceOrBasement);

public sealed record QuoteScopeView(bool Networking, bool Security, bool Voip);

public sealed record QuoteWholeHomeView(
    QuoteScopeView? Scope,
    string? InternetSpeed,
    bool? HasOwnEquipment,
    string? EquipmentDescription,
    string? NetworkingBrand,
    string? SecurityBrand,
    string? SurveyPreference,
    string? NetworkingDetails,
    string? SecurityDetails,
    string? VoipDetails,
    string? Notes);

// The lan-typed members are null for a car quote, whose request is in Car (null for a lan quote).
public sealed record QuoteRequestView(
    QuoteAddressView? Address,
    QuoteHomeView? HomeInfo,
    string? Centralization,
    QuoteWholeHomeView? WholeHome,
    CarQuoteView? Car = null);

// The quote's live invoice (any but Cancelled), for the link on the quote page.
public sealed record QuoteInvoiceView(string InvoiceNumber, string Status);

public sealed record QuoteDetail(
    string Site,
    string QuoteNumber,
    string Status,
    string Kind,
    string KindLabel,
    QuoteCustomerView Customer,
    QuoteRequestView Request,
    IReadOnlyList<QuoteLineView> Lines,
    decimal Subtotal,
    decimal DiscountPercent,
    decimal Total,
    decimal Deposit,
    bool Priced,
    IReadOnlyList<QuoteAppointmentView> Appointments,
    IReadOnlyList<string> AllowedStatuses,
    bool Editable,
    QuoteInvoiceView? Invoice,
    bool CanInvoice,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

// CanBeExistingPanel: a line of this item may be marked as one the customer already has (Core's rule, PriceCodes).
public sealed record QuoteBuilderItem(Guid Id, string Code, string Name, string Category, string UnitLabel, decimal Price, bool CanBeExistingPanel);

// What the builder offers: the site's labor rate (null when it has none), the catalog items that may be lines, and the
// percent of the fee inside a purchased equipment line (null for a site that does not take equipment lines).
public sealed record QuoteBuilder(decimal? LaborRate, IReadOnlyList<QuoteBuilderItem> Items, decimal? EquipmentFeePercent);

// A priced line of the calculate answer. UnitCost and Fee (what we paid for one, and the fee left inside the line's price)
// are set on a purchased equipment line only.
public sealed record QuoteCalculatedLineView(
    Guid? CatalogItemId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    bool IsLabor,
    decimal? LaborHours,
    decimal? UnitCost,
    decimal? Fee)
{
    public static QuoteCalculatedLineView From(CustomCalculatedLine line) => new(
        line.CatalogItemId,
        line.Description,
        line.Quantity,
        line.UnitPrice,
        line.LineTotal,
        line.IsLabor,
        line.LaborHours,
        line.UnitCost,
        QuoteCalculator.EquipmentFee(line));
}

// The answer of the calculate endpoint: every amount a save would store, and nothing written.
public sealed record QuoteCalculationView(
    IReadOnlyList<QuoteCalculatedLineView> Lines,
    decimal DiscountPercent,
    decimal Subtotal,
    decimal Total,
    decimal Deposit,
    bool Priced);

// The admin's view of the quotes of the business sites. A list reads every site it names, each through that site's
// own context and never in one query; every other call names exactly one site, taken from the route and checked
// against the two business sites. The route's site and number, every query value and every body are untrusted.
// The status workflow, the editable statuses and every amount live in Core and are only asked here: the one
// calculation (QuoteCalculator.CalculateCustom) prices the preview and the save alike.
//
// Every write is one transaction across the site's schema and core, and lands only while the quote is still the
// one the admin saw (its status and its updated_at, which every write moves). The conditional UPDATE takes the
// quote row's lock first, so two saves from one version take turns and the second finds nothing to update; the
// public booking reads the same row FOR SHARE, so a rejection and a booking take turns too.
public sealed partial class QuoteAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    TimeProvider clock,
    ILogger<QuoteAdmin> logger)
{
    private const string NotFoundSentence = "There is no such quote.";
    private const string ChangedSentence = "This quote changed since you opened it; reload it.";
    // The most a set of lines can honestly weigh: 100 lines, each at worst a labor line whose 200-character description is
    // escaped \uXXXX (6 bytes a character, 1200 bytes) and about 100 bytes of the rest, so about 130 KB, with room to spare
    // for whitespace. A body over it is a 413 before anything is parsed.
    internal const int MaxLinesBodyBytes = 192 * 1024;

    private const string BookedSentence = "This quote has a booked appointment. Cancel the appointment first.";
    private const string InvoicedSentence = "This quote has invoice {0}. Cancel the invoice first.";

    private static readonly JsonSerializerOptions StoredOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public async Task<IResult> ListAsync(HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;

        // A parameter given twice reads as "lan,car", which no value matches: a 400, not a guess.
        var errors = QuoteListQueryValidator.Validate(
            query["site"].ToString(),
            query["status"].ToString(),
            query["q"].ToString(),
            query["limit"].ToString(),
            query["before"].ToString(),
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var rows = new List<(Site Site, QuoteListItem Item)>();
        foreach (var site in BusinessSites.All.Where(site => parsed!.Site is null || parsed.Site == site))
        {
            var db = SiteDbContexts.For(services, site);
            foreach (var item in await ReadSiteAsync(db, parsed!, cancellationToken))
            {
                rows.Add((site, item));
            }
        }

        // The order every page and the cursor agree on: newest first, then the site's name, then the number
        // high to low (ordinal, so the database's collation never matters for digits).
        var ordered = rows
            .OrderByDescending(row => row.Item.CreatedAt)
            .ThenBy(row => row.Site.Schema(), StringComparer.Ordinal)
            .ThenByDescending(row => row.Item.QuoteNumber, StringComparer.Ordinal)
            .ToList();

        // Each site gave up to limit + 1 rows: more than limit here means a next page exists.
        var items = ordered.Take(parsed!.Limit).ToList();
        string? next = null;
        if (ordered.Count > parsed.Limit)
        {
            var last = items[^1];
            next = new QuoteCursor(last.Item.CreatedAt, last.Site, last.Item.QuoteNumber).Encode();
        }

        return Results.Json(new QuotePage([.. items.Select(row => row.Item)], next));
    }

    public async Task<IResult> GetAsync(string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, quoteNumber, out var parsedSite))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, quoteNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> BuilderAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound();
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var items = await LoadItemsAsync(db, cancellationToken);
        var rate = await LaborRateAsync(parsedSite, cancellationToken);
        return Results.Json(new QuoteBuilder(
            rate,
            [
                .. items
                    .Where(entry => entry.Item.IsLineable)
                    .OrderBy(entry => entry.SortOrder)
                    .ThenBy(entry => entry.Item.Code, StringComparer.Ordinal)
                    .Select(entry => new QuoteBuilderItem(
                        entry.Item.Id,
                        entry.Item.Code,
                        entry.Item.Name,
                        entry.Item.Category,
                        entry.Item.UnitLabel,
                        entry.Item.Price,
                        PriceCodes.CanBeExistingPanel(entry.Item.Code))),
            ],
            TakesEquipment(parsedSite) ? QuoteCalculator.EquipmentFeePercent : null));
    }

    // Prices a set of lines for a quote and writes nothing.
    public async Task<IResult> CalculateAsync(string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, quoteNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<QuoteLinesInput>(http.Request, cancellationToken, MaxLinesBodyBytes);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var kind = await db.Quotes
            .AsNoTracking()
            .Where(row => row.QuoteNumber == quoteNumber)
            .Select(row => row.Kind)
            .SingleOrDefaultAsync(cancellationToken);
        if (kind is null)
        {
            return NotFound();
        }

        var (refusal, prepared) = await PrepareAsync(db, parsedSite, kind, input, requireVersion: false, cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var calculation = prepared!.Calculation;
        return Results.Json(new QuoteCalculationView(
            [.. calculation.Lines.Select(QuoteCalculatedLineView.From)],
            calculation.DiscountPercent,
            calculation.Subtotal,
            calculation.Total,
            calculation.Deposit,
            calculation.Lines.Count > 0));
    }

    // Replaces the whole set of lines, with the discount, and every amount of the quote with them.
    public async Task<IResult> PutLinesAsync(string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, quoteNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<QuoteLinesInput>(http.Request, cancellationToken, MaxLinesBodyBytes);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => SaveLinesAsync(db, parsedSite, quoteNumber, input, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, quoteNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> PatchAsync(string site, string quoteNumber, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, quoteNumber, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<QuotePatchInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = QuotePatchValidator.Validate(input, out var patch);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => MoveAsync(db, parsedSite, quoteNumber, patch!, actor, ip, token),
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, quoteNumber, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // Inside the transaction. Returns the refusal, or null once the lines are written.
    private async Task<IResult?> SaveLinesAsync(
        BusinessDbContext db,
        Site site,
        string quoteNumber,
        QuoteLinesInput? input,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await ReadCurrentAsync(db, quoteNumber, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var (refusal, prepared) = await PrepareAsync(db, site, current.Kind, input, requireVersion: true, cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var request = prepared!.Request;
        var calculation = prepared.Calculation;

        // The version the admin saw, as the database holds it (timestamptz, so UTC, to the microsecond).
        var expectedAt = request.ExpectedUpdatedAt!.Value.ToUniversalTime();
        if (current.Status != request.ExpectedStatus || current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        if (!QuoteWorkflow.CanEditLines(current.Status))
        {
            return Conflict($"This quote is {Said(current.Status)}, so its lines can't be changed.");
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.Quotes
            .Where(row => row.QuoteNumber == quoteNumber && row.Status == current.Status && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.DiscountPercent, calculation.DiscountPercent)
                    .SetProperty(row => row.Subtotal, calculation.Subtotal)
                    .SetProperty(row => row.Total, calculation.Total)
                    .SetProperty(row => row.Deposit, calculation.Deposit)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // The lock above is held to the end of the transaction: the old set goes and the new one comes in whole,
        // or neither does.
        await db.QuoteLines.Where(line => line.QuoteId == current.Id).ExecuteDeleteAsync(cancellationToken);
        for (var i = 0; i < calculation.Lines.Count; i++)
        {
            var line = calculation.Lines[i];
            db.QuoteLines.Add(new QuoteLine
            {
                QuoteId = current.Id,
                CatalogItemId = line.CatalogItemId,
                Description = line.Description,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                LineTotal = line.LineTotal,
                IsLabor = line.IsLabor,
                LaborHours = line.LaborHours,
                UnitCost = line.UnitCost,
                SortOrder = i,
            });
        }

        await db.SaveChangesAsync(cancellationToken);

        // Who, how many lines and the amounts: never the lines' descriptions.
        await audit.WriteForSiteAsync(
            site,
            AuditActions.QuotePrice,
            AuditActions.QuoteEntity,
            quoteNumber,
            actor,
            ip,
            new
            {
                lineCount = calculation.Lines.Count,
                fromTotal = current.Total,
                toTotal = calculation.Total,
                discountPercent = calculation.DiscountPercent,
            },
            cancellationToken);
        return null;
    }

    // Inside the transaction. Returns the refusal, or null once the status is written.
    private async Task<IResult?> MoveAsync(
        BusinessDbContext db,
        Site site,
        string quoteNumber,
        QuotePatch patch,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await ReadCurrentAsync(db, quoteNumber, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = patch.ExpectedUpdatedAt.ToUniversalTime();
        if (current.Status != patch.Expected || current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        if (!QuoteWorkflow.IsAllowed(patch.Expected, patch.To))
        {
            return Conflict($"This quote is {Said(patch.Expected)}, so it can't move to {Said(patch.To)}.");
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.Quotes
            .Where(row => row.QuoteNumber == quoteNumber && row.Status == patch.Expected && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.Status, patch.To).SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // After the update, which holds the quote row's lock: an invoice made from this quote (a conversion takes the same
        // lock first) is seen here, and the quote then moves only from Approved to Completed. The rollback takes the
        // update with it.
        if (await InvoiceData.LiveInvoiceAsync(db, current.Id, cancellationToken) is { } live
            && !QuoteWorkflow.IsAllowed(patch.Expected, patch.To, hasLiveInvoice: true))
        {
            throw new AdminRefusedException(Conflict(string.Format(CultureInfo.InvariantCulture, InvoicedSentence, live.Number)));
        }

        if (patch.To == QuoteStatus.Rejected)
        {
            // After the update, which holds the quote row's lock: a booking that read the row FOR SHARE first has
            // committed by now, and one that comes later waits for this transaction and finds the quote Rejected.
            // This is a new statement, so it sees that booking's appointment. The rollback takes the update with it.
            AppointmentStatus[] active = [.. AppointmentStatuses.Blocking];
            if (await db.Appointments.AnyAsync(a => a.QuoteId == current.Id && active.Contains(a.Status), cancellationToken))
            {
                throw new AdminRefusedException(Conflict(BookedSentence));
            }
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.QuoteUpdate,
            AuditActions.QuoteEntity,
            quoteNumber,
            actor,
            ip,
            new { from = patch.Expected.ToString(), to = patch.To.ToString() },
            cancellationToken);
        return null;
    }

    // Reads the catalog, the labor rate and the price book, checks the body against them and prices it: the one
    // path both the calculate endpoint and the save take, so the preview and the stored amounts cannot differ.
    private async Task<(IResult? Refusal, Prepared? Prepared)> PrepareAsync(
        BusinessDbContext db,
        Site site,
        string kind,
        QuoteLinesInput? input,
        bool requireVersion,
        CancellationToken cancellationToken)
    {
        if (!QuoteKinds.Priceable.Contains(kind))
        {
            return (Conflict("This quote can't be priced by hand."), null);
        }

        var catalog = (await LoadItemsAsync(db, cancellationToken)).ToDictionary(entry => entry.Item.Id, entry => entry.Item);
        var rate = await LaborRateAsync(site, cancellationToken);
        var errors = QuoteLinesValidator.Validate(input, catalog, rate, requireVersion, TakesEquipment(site), out var request);
        if (!errors.IsValid)
        {
            return (Results.ValidationProblem(errors.ToDictionary()), null);
        }

        var book = await PublicForms.LoadPriceBookAsync(db, cancellationToken);
        try
        {
            var calculation = QuoteCalculator.CalculateCustom(book, kind, request!.Lines, request.DiscountPercent, rate);
            return (null, new Prepared(request, calculation));
        }
        catch (PricingUnavailableException e)
        {
            // A fault of ours, not the client's: say so and log it. A zero deposit is never guessed.
            logger.LogError(
                "Pricing is not available: the active catalog item {Code} is missing, so a quote was not priced.",
                e.Code);
            return (
                Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    detail: "Pricing isn't available right now. Please try again later."),
                null);
        }
        catch (QuoteAmountTooLargeException)
        {
            return (
                Results.ValidationProblem(new Dictionary<string, string[]> { ["lines"] = ["The amounts are too large."] }),
                null);
        }
    }

    // Purchased equipment, with the fee inside its price, is a lan promise: car's pages make none.
    private static bool TakesEquipment(Site site) => site == Site.Lan;

    // Every catalog item of the site, with its position, for the builder's list and for checking a line.
    private static async Task<List<(BuilderItem Item, int SortOrder)>> LoadItemsAsync(BusinessDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.CatalogItems
            .AsNoTracking()
            .Select(item => new { item.Id, item.Code, item.Name, item.Category, item.UnitLabel, item.Price, item.UnitType, item.IsActive, item.SortOrder })
            .ToListAsync(cancellationToken);
        return
        [
            .. rows.Select(row => (
                new BuilderItem(row.Id, row.Code, row.Name, row.Category, row.UnitLabel, row.Price, row.UnitType, row.IsActive),
                row.SortOrder)),
        ];
    }

    // The site's labor rate from core.settings, or null when there is none or it is not usable.
    private async Task<decimal?> LaborRateAsync(Site site, CancellationToken cancellationToken)
    {
        var json = await core.Settings
            .AsNoTracking()
            .Where(setting => setting.Site == site)
            .Select(setting => setting.Data)
            .SingleOrDefaultAsync(cancellationToken);
        return LaborRate.FromSettings(json);
    }

    private static Task<Current?> ReadCurrentAsync(BusinessDbContext db, string quoteNumber, CancellationToken cancellationToken) =>
        db.Quotes
            .AsNoTracking()
            .Where(row => row.QuoteNumber == quoteNumber)
            .Select(row => new Current(row.Id, row.Kind, row.Status, row.Total, row.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken);

    // The query of one site. Up to limit + 1 rows, so the caller can tell whether another page exists.
    private static async Task<List<QuoteListItem>> ReadSiteAsync(BusinessDbContext db, QuoteListQuery query, CancellationToken cancellationToken)
    {
        var rows =
            from q in db.Quotes.AsNoTracking()
            join c in db.Customers.AsNoTracking() on q.CustomerId equals c.Id
            select new
            {
                q.QuoteNumber,
                q.Status,
                q.Kind,
                c.Name,
                c.Email,
                q.Total,
                q.Deposit,
                HasLines = q.Lines.Any(),
                q.CreatedAt,
                q.UpdatedAt,
            };

        if (query.Status is { } status)
        {
            rows = rows.Where(row => row.Status == status);
        }

        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            rows = rows.Where(row =>
                EF.Functions.ILike(row.Name, pattern, "\\")
                || EF.Functions.ILike(row.Email, pattern, "\\")
                || EF.Functions.ILike(row.QuoteNumber, pattern, "\\"));
        }

        if (query.Before is { } cursor)
        {
            var at = cursor.CreatedAt;
            var number = cursor.QuoteNumber;
            var order = string.CompareOrdinal(db.Site.Schema(), cursor.Site.Schema());

            // Strictly after the cursor row in (created at desc, site asc, number desc).
            rows = order switch
            {
                < 0 => rows.Where(row => row.CreatedAt < at),
                > 0 => rows.Where(row => row.CreatedAt <= at),
                _ => rows.Where(row => row.CreatedAt < at || (row.CreatedAt == at && row.QuoteNumber.CompareTo(number) < 0)),
            };
        }

        var site = db.Site.Schema();
        var found = await rows
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.QuoteNumber)
            .Take(query.Limit + 1)
            .ToListAsync(cancellationToken);
        return
        [
            .. found.Select(row => new QuoteListItem(
                site,
                row.QuoteNumber,
                row.Status.ToString(),
                row.Kind,
                row.Name,
                row.Total,
                row.Deposit,
                row.HasLines,
                row.CreatedAt,
                row.UpdatedAt)),
        ];
    }

    // The detail is several queries (the quote, its lines, its appointments, its live invoice): one snapshot, so a change
    // meanwhile cannot show a quote that never was (an invoice that is not there for a status that says it is).
    private async Task<QuoteDetail?> FindAsync(Site site, string quoteNumber, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        return await ReadSnapshot.ExecuteAsync(db, ct => ReadDetailAsync(db, site, quoteNumber, ct), cancellationToken);
    }

    private static async Task<QuoteDetail?> ReadDetailAsync(BusinessDbContext db, Site site, string quoteNumber, CancellationToken cancellationToken)
    {
        var row = await db.Quotes.AsNoTracking().Where(quote => quote.QuoteNumber == quoteNumber).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == row.CustomerId).SingleAsync(cancellationToken);
        var lines = await db.QuoteLines
            .AsNoTracking()
            .Where(line => line.QuoteId == row.Id)
            .OrderBy(line => line.SortOrder)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);

        // A line is a panel the customer already has by its item and its price (the rule is Core's).
        var itemIds = lines.Where(line => line.CatalogItemId is not null).Select(line => line.CatalogItemId!.Value).Distinct().ToList();
        var codes = await db.CatalogItems
            .AsNoTracking()
            .Where(item => itemIds.Contains(item.Id))
            .Select(item => new { item.Id, item.Code })
            .ToDictionaryAsync(item => item.Id, item => item.Code, cancellationToken);

        // Newest first.
        var appointments = await db.Appointments
            .AsNoTracking()
            .Where(a => a.QuoteId == row.Id)
            .OrderByDescending(a => a.StartsAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new { a.Id, a.StartsAt, a.Status })
            .ToListAsync(cancellationToken);

        var live = await InvoiceData.LiveInvoiceAsync(db, row.Id, cancellationToken);
        var options = SiteOptions.Find(site)?.Quote;
        var stored = ReadDetails(row.Details);

        // A car quote is read as car's, by the schema it lives in: its request is the car part, and the lan parts are null.
        var request = site == Site.Car ? new QuoteRequestView(null, null, null, null, CarRequestViews.Quote(row.Details)) : ViewRequest(options, stored);
        return new QuoteDetail(
            site.Schema(),
            row.QuoteNumber,
            row.Status.ToString(),
            row.Kind,
            SiteOptions.BookingFor(site).QuoteKinds.LabelOf(row.Kind) ?? row.Kind,
            ViewCustomer(customer, stored),
            request,
            [
                .. lines.Select(line => new QuoteLineView(
                    line.Id,
                    line.CatalogItemId,
                    line.Description,
                    line.Quantity,
                    line.UnitPrice,
                    line.LineTotal,
                    line.IsLabor,
                    line.LaborHours,
                    !line.IsLabor
                        && line.CatalogItemId is { } itemId
                        && QuoteCalculator.IsExistingPanelLine(codes.GetValueOrDefault(itemId), line.UnitPrice),
                    line.UnitCost,
                    line.UnitCost is { } cost ? QuoteCalculator.EquipmentFee(line.Quantity, cost, line.LineTotal) : null)),
            ],
            row.Subtotal,
            row.DiscountPercent,
            row.Total,
            row.Deposit,
            lines.Count > 0,
            [.. appointments.Select(a => new QuoteAppointmentView(a.Id, a.StartsAt, a.Status.ToString()))],
            [.. QuoteWorkflow.AllowedFrom(row.Status, live is not null).Select(allowed => allowed.ToString())],
            QuoteWorkflow.CanEditLines(row.Status),
            live is { } found ? new QuoteInvoiceView(found.Number, found.Status.ToString()) : null,

            // Priced is the test the conversion makes too: a line, and a total over 0 (a 0 is not a price).
            live is null && QuoteWorkflow.CanInvoice(row.Status) && lines.Count > 0 && row.Total > 0m,
            row.CreatedAt,
            row.UpdatedAt);
    }

    // The customer as the admin sees them with a quote: the phone is the customer row's, or, when that has none, the
    // one given with this quote (which the public form keeps in the quote's details and never writes to an existing
    // customer). An invoice shows its customer the same way, through its quote.
    internal static QuoteCustomerView ViewCustomer(Customer customer, string quoteDetailsJson) =>
        ViewCustomer(customer, ReadDetails(quoteDetailsJson));

    private static QuoteCustomerView ViewCustomer(Customer customer, StoredDetails stored) =>
        new(customer.Name, customer.Email, Blank(customer.Phone) ?? Blank(stored.Customer?.Phone));

    // What the quote's details hold that the admin shows. Stored text that is not the expected JSON shows nothing.
    private static StoredDetails ReadDetails(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredDetails>(json, StoredOptions) ?? new StoredDetails(null, null, null, null, null);
        }
        catch (JsonException)
        {
            return new StoredDetails(null, null, null, null, null);
        }
    }

    // What the customer sent, with the contract's labels where the site has them. A value the contract no longer
    // lists is shown as it was stored.
    private static QuoteRequestView ViewRequest(QuoteOptions? options, StoredDetails stored)
    {
        var home = stored.HomeInfo is { } h
            ? h with { HomeAge = Labelled(options?.HomeAge, h.HomeAge), AtticAccess = Labelled(options?.AtticAccess, h.AtticAccess) }
            : null;
        var whole = stored.WholeHome is { } w
            ? w with
            {
                NetworkingBrand = Labelled(options?.NetworkingBrand, w.NetworkingBrand),
                SecurityBrand = Labelled(options?.SecurityBrand, w.SecurityBrand),
                SurveyPreference = Labelled(options?.SurveyPreference, w.SurveyPreference),
            }
            : null;
        return new QuoteRequestView(stored.Address, home, Labelled(options?.Centralization, stored.Centralization), whole);
    }

    private static string? Labelled(IReadOnlyList<Option>? list, string? value) =>
        value is null ? null : list?.LabelOf(value) ?? value;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    // "Pending" as the middle of a sentence says it: "pending".
    private static string Said(QuoteStatus status) => AdminText.Label(status).ToLowerInvariant();

    internal static bool TryRoute(string site, string quoteNumber, out Site parsed) =>
        BusinessSites.TryParse(site, out parsed) && QuoteNumberShape().IsMatch(quoteNumber);

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);

    [GeneratedRegex(@"^[0-9]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteNumberShape();

    private sealed record Prepared(QuoteLinesRequest Request, CustomQuoteCalculation Calculation);

    private sealed record Current(Guid Id, string Kind, QuoteStatus Status, decimal Total, DateTimeOffset UpdatedAt);

    // What the public form stored in the quote's details that the admin shows (the rest is not read).
    private sealed record StoredDetails(
        QuoteAddressView? Address,
        QuoteHomeView? HomeInfo,
        string? Centralization,
        QuoteWholeHomeView? WholeHome,
        StoredCustomer? Customer);

    // The phone the customer gave with this quote: the public form keeps an existing customer's row as it was, so a
    // phone given now is only here.
    private sealed record StoredCustomer(string? Phone);
}
