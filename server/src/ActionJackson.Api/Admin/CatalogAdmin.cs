using System.Globalization;
using System.Security.Claims;
using ActionJackson.Api.Business;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Seed;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find an item and see what the editor may do with it.
public sealed record CatalogListItem(
    Guid Id,
    string Code,
    string Name,
    string Category,
    string UnitType,
    string UnitLabel,
    decimal Price,
    bool IsActive,
    int SortOrder,
    bool Protected,
    bool Seeded,
    bool CanDelete,
    int ComponentCount,
    DateTimeOffset UpdatedAt);

// Categories and unit types are what the page's filter and its form offer, so it keeps no list of its own.
public sealed record CatalogListView(
    string Site,
    IReadOnlyList<CatalogListItem> Items,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> UnitTypes);

// A part of an item (Components), or an item that has this one as a part (UsedBy). The quantity is of the part in the parent.
public sealed record CatalogPartView(Guid ItemId, string Code, string Name, decimal Quantity, bool IsActive);

public sealed record CatalogDetail(
    string Site,
    Guid Id,
    string Code,
    string Name,
    string Description,
    string Category,
    string UnitType,
    string UnitLabel,
    decimal Price,
    decimal? ThresholdAmount,
    decimal? MaterialCost,
    string? CostUnitType,
    decimal? LaborHours,
    string? PurchaseUrl,
    bool IsActive,
    int SortOrder,
    bool Protected,
    string? ProtectedReason,
    bool Seeded,
    bool CanDelete,
    string? DeleteBlockedReason,
    IReadOnlyList<CatalogPartView> Components,
    IReadOnlyList<CatalogPartView> UsedBy,
    IReadOnlyList<string> UnitTypes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

// The admin's view of a site's catalog: the items that price quotes and invoices, with their parts lists. Every call names
// exactly one site, taken from the route and checked against the two business sites, and reads that site's own context; the
// route's id, every query value and every body are untrusted.
//
// The public quote cannot do without the items of PriceCodes (a missing or inactive one is a 503 for every customer), so those
// cannot be turned off, deleted or given another code or unit type (Core's CatalogRules.IsProtected, the one copy), and an item
// the seeder would bring back at the next start (DatabaseSeed.IsSeededCatalogCode) cannot be deleted either. Only a superadmin
// deletes; the route says so, on top of the group's policy.
//
// Every write is one transaction across the site's schema and core, and lands only while the item is still the one the admin
// saw (its updated_at, which every write moves). A parts-list save takes the site's parts lock first, so two saves cannot each
// pass the loop check against the other's old list.
public sealed class CatalogAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    TimeProvider clock)
{
    private const string NotFoundSentence = "There is no such catalog item.";
    private const string ChangedSentence = "This item changed since you opened it; reload it.";
    private const string CodeIndex = "ix_catalog_items_code";

    public async Task<IResult> ListAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound();
        }

        var query = http.Request.Query;
        var errors = CatalogListQueryValidator.Validate(query["q"].ToString(), query["active"].ToString(), query["category"].ToString(), out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var isSuper = IsSuperAdmin(http);
        var view = await ReadSnapshot.ExecuteAsync(db, token => ReadListAsync(db, parsedSite, parsed!, isSuper, token), cancellationToken);
        return Results.Json(view);
    }

    public async Task<IResult> GetAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var itemId))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, itemId, IsSuperAdmin(http), cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> CreateAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!BusinessSites.TryParse(site, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<CatalogItemInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = CatalogCreateValidator.Validate(input, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = Who(http);
        var created = Guid.Empty;
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            async token =>
            {
                var (result, id) = await InsertAsync(db, parsedSite, request!, actor, ip, token);
                created = id;
                return result;
            },
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, created, IsSuperAdmin(http), cancellationToken);
        return detail is null
            ? NotFound()
            : Results.Created($"/api/admin/{parsedSite.Schema()}/catalog/{created}", detail);
    }

    public async Task<IResult> PutAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var itemId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<CatalogItemInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => UpdateAsync(db, parsedSite, itemId, input, actor, ip, token),
            cancellationToken);
        return refusal ?? await DetailResultAsync(parsedSite, itemId, http, cancellationToken);
    }

    public async Task<IResult> PatchActiveAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var itemId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<CatalogActiveInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = CatalogActiveValidator.Validate(input, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => SetActiveAsync(db, parsedSite, itemId, request!, actor, ip, token),
            cancellationToken);
        return refusal ?? await DetailResultAsync(parsedSite, itemId, http, cancellationToken);
    }

    public async Task<IResult> PutComponentsAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var itemId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<CatalogComponentsInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => ReplaceComponentsAsync(db, parsedSite, itemId, input, actor, ip, token),
            cancellationToken);
        return refusal ?? await DetailResultAsync(parsedSite, itemId, http, cancellationToken);
    }

    public async Task<IResult> DeleteAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var itemId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<CatalogDeleteInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = CatalogDeleteValidator.Validate(input, out var expected);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => RemoveAsync(db, parsedSite, itemId, expected!.Value, actor, ip, token),
            cancellationToken);
        return refusal ?? Results.NoContent();
    }

    // ---- inside a transaction: each returns the refusal, or null once it has written (or had nothing to write) ----

    private async Task<(IResult? Refusal, Guid Id)> InsertAsync(
        BusinessDbContext db,
        Site site,
        CatalogCreateRequest request,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        if (await db.CatalogItems.AnyAsync(item => item.Code == request.Code, cancellationToken))
        {
            return (CodeTaken(), Guid.Empty);
        }

        var now = clock.GetUtcNow();
        var fields = request.Fields;
        var item = new CatalogItem
        {
            Code = request.Code,
            Name = fields.Name,
            Description = fields.Description,
            Category = fields.Category,
            UnitType = fields.UnitType,
            UnitLabel = fields.UnitLabel,
            Price = fields.Price,
            ThresholdAmount = fields.ThresholdAmount,
            MaterialCost = fields.MaterialCost,
            CostUnitType = fields.CostUnitType,
            LaborHours = fields.LaborHours,
            PurchaseUrl = fields.PurchaseUrl,
            IsActive = true,
            SortOrder = fields.SortOrder,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.CatalogItems.Add(item);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (UniqueNumber.IsUniqueViolation(e, CodeIndex))
        {
            // Two requests for one code that both passed the check: the index decides, the other's insert fails. The
            // transaction is aborted, so this rolls back and answers.
            throw new AdminRefusedException(CodeTaken());
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.CatalogCreate,
            AuditActions.CatalogEntity,
            item.Code,
            actor,
            ip,
            new { code = item.Code, name = item.Name, price = item.Price },
            cancellationToken);
        return (null, item.Id);
    }

    private async Task<IResult?> UpdateAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        CatalogItemInput? input,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var errors = CatalogUpdateValidator.Validate(input, current.UnitType, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var isProtected = CatalogRules.IsProtected(current.Code);
        if (request!.Code is { } sentCode && !string.Equals(sentCode, current.Code, StringComparison.Ordinal))
        {
            return isProtected
                ? Conflict(CatalogRules.ProtectedCode)
                : Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = [CatalogRules.CodeFixed] });
        }

        var expectedAt = request.ExpectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var fields = request.Fields;
        if (isProtected && fields.UnitType != current.UnitType)
        {
            return Conflict(CatalogRules.ProtectedUnitType);
        }

        var changed = ChangedFields(current, fields);
        if (changed.Count == 0)
        {
            return null;
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.CatalogItems
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Name, fields.Name)
                    .SetProperty(row => row.Description, fields.Description)
                    .SetProperty(row => row.Category, fields.Category)
                    .SetProperty(row => row.UnitType, fields.UnitType)
                    .SetProperty(row => row.UnitLabel, fields.UnitLabel)
                    .SetProperty(row => row.Price, fields.Price)
                    .SetProperty(row => row.ThresholdAmount, fields.ThresholdAmount)
                    .SetProperty(row => row.MaterialCost, fields.MaterialCost)
                    .SetProperty(row => row.CostUnitType, fields.CostUnitType)
                    .SetProperty(row => row.LaborHours, fields.LaborHours)
                    .SetProperty(row => row.PurchaseUrl, fields.PurchaseUrl)
                    .SetProperty(row => row.SortOrder, fields.SortOrder)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // The names of the fields that changed and the price before and after: never the text of a field.
        await audit.WriteForSiteAsync(
            site,
            AuditActions.CatalogUpdate,
            AuditActions.CatalogEntity,
            current.Code,
            actor,
            ip,
            new { code = current.Code, fields = changed, fromPrice = current.Price, toPrice = fields.Price },
            cancellationToken);
        return null;
    }

    private async Task<IResult?> SetActiveAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        CatalogActiveRequest request,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        var current = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        // Turning an item the public quote needs off is what makes every quote a 503. Turning one on is always fine.
        if (!request.IsActive && CatalogRules.IsProtected(current.Code))
        {
            return Conflict(CatalogRules.ProtectedTurnOff);
        }

        var expectedAt = request.ExpectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        if (current.IsActive == request.IsActive)
        {
            return null;
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.CatalogItems
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.IsActive, request.IsActive).SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.CatalogActive,
            AuditActions.CatalogEntity,
            current.Code,
            actor,
            ip,
            new { code = current.Code, from = current.IsActive, to = request.IsActive },
            cancellationToken);
        return null;
    }

    private async Task<IResult?> ReplaceComponentsAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        CatalogComponentsInput? input,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        // First, and held to the end of the transaction: the lists of the site's items are read after it, so a save that
        // was waiting reads the other's committed list and finds the loop the two would make.
        await LockPartsAsync(db, site, cancellationToken);

        var current = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var siteItems = (await db.CatalogItems.AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken)).ToHashSet();
        var others = await db.CatalogItemComponents
            .AsNoTracking()
            .Where(part => part.ParentId != id)
            .Select(part => new { part.ParentId, part.ComponentId })
            .ToListAsync(cancellationToken);
        var edges = others
            .GroupBy(part => part.ParentId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<Guid>)[.. group.Select(part => part.ComponentId)]);

        var errors = CatalogComponentsValidator.Validate(input, id, siteItems, edges, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var expectedAt = request!.ExpectedUpdatedAt.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var existing = await db.CatalogItemComponents.AsNoTracking().Where(part => part.ParentId == id).ToListAsync(cancellationToken);
        var same = existing.Count == request.Components.Count
            && request.Components.All(line => existing.Any(part => part.ComponentId == line.ComponentId && part.Quantity == line.Quantity));
        if (same)
        {
            return null;
        }

        // The item's own version moves with its parts, so a page that was open on the old list is told to reload.
        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.CatalogItems
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, now), cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        await db.CatalogItemComponents.Where(part => part.ParentId == id).ExecuteDeleteAsync(cancellationToken);
        foreach (var line in request.Components)
        {
            db.CatalogItemComponents.Add(new CatalogItemComponent { ParentId = id, ComponentId = line.ComponentId, Quantity = line.Quantity });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (IsForeignKeyViolation(e))
        {
            // A part deleted between the read and the insert: the transaction is aborted, so this rolls back and answers.
            throw new AdminRefusedException(Conflict("An item you chose was deleted just now. Reload the page."));
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.CatalogComponents,
            AuditActions.CatalogEntity,
            current.Code,
            actor,
            ip,
            new { code = current.Code, count = request.Components.Count },
            cancellationToken);
        return null;
    }

    private async Task<IResult?> RemoveAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        DateTimeOffset expected,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        // First, like a save of a parts list, and held to the end of the transaction: a save that started earlier has committed
        // when the item is read, so the used-by checks below see its parts, and one that starts later waits and finds the item
        // gone. The saves of a vehicle price (the car site's price list, which names items as parts) take this lock too, after their
        // own: that is the one order everywhere, so the two never wait on each other in turn. Only the saves of parts lists and of
        // vehicle prices are kept out: another writer of the item's own row (an edit, the active switch)
        // is told apart by the version check below, and a part row made by a path that skips this lock is the backstop's case.
        await LockPartsAsync(db, site, cancellationToken);

        var current = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = expected.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        // Only a superadmin gets here (the route says so): who may delete is not asked again.
        if (DeleteBlock(site, current.Code, isSuperAdmin: true, await UsedByAsync(db, id, cancellationToken), await UsedByPricesAsync(db, id, cancellationToken)) is { } blocked)
        {
            return Conflict(blocked);
        }

        // The row's lock, then the check again: the parts lock already keeps a save of a parts list out, so this is the version
        // check and a backstop, and the delete itself is the last word (the database refuses an item that is still a part).
        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.CatalogItems
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, now), cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        if (DeleteBlock(site, current.Code, isSuperAdmin: true, await UsedByAsync(db, id, cancellationToken), await UsedByPricesAsync(db, id, cancellationToken)) is { } usedNow)
        {
            throw new AdminRefusedException(Conflict(usedNow));
        }

        try
        {
            await db.CatalogItemComponents.Where(part => part.ParentId == id).ExecuteDeleteAsync(cancellationToken);
            await db.CatalogItems.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception e) when (IsForeignKeyViolation(e))
        {
            // Another item took this one as a part a moment ago. Quote and invoice lines are not in the way: they keep their
            // text and lose only the link.
            throw new AdminRefusedException(Conflict("Another item just took this one as a part. Reload the page."));
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.CatalogDelete,
            AuditActions.CatalogEntity,
            current.Code,
            actor,
            ip,
            new { code = current.Code },
            cancellationToken);
        return null;
    }

    // ---- reads ----

    private async Task<IResult> DetailResultAsync(Site site, Guid id, HttpContext http, CancellationToken cancellationToken)
    {
        var detail = await FindAsync(site, id, IsSuperAdmin(http), cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // The detail is several queries (the item, its parts, the items that use it): one snapshot, so a change meanwhile cannot show
    // a page that never was.
    private async Task<CatalogDetail?> FindAsync(Site site, Guid id, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        return await ReadSnapshot.ExecuteAsync(db, token => ReadDetailAsync(db, site, id, isSuperAdmin, token), cancellationToken);
    }

    private static async Task<CatalogDetail?> ReadDetailAsync(BusinessDbContext db, Site site, Guid id, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var item = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (item is null)
        {
            return null;
        }

        var parts = await (
            from part in db.CatalogItemComponents.AsNoTracking()
            where part.ParentId == id
            join component in db.CatalogItems.AsNoTracking() on part.ComponentId equals component.Id
            select new CatalogPartView(component.Id, component.Code, component.Name, part.Quantity, component.IsActive))
            .ToListAsync(cancellationToken);
        var usedBy = await (
            from part in db.CatalogItemComponents.AsNoTracking()
            where part.ComponentId == id
            join parent in db.CatalogItems.AsNoTracking() on part.ParentId equals parent.Id
            select new CatalogPartView(parent.Id, parent.Code, parent.Name, part.Quantity, parent.IsActive))
            .ToListAsync(cancellationToken);

        parts = [.. parts.OrderBy(part => part.Code, StringComparer.Ordinal)];
        usedBy = [.. usedBy.OrderBy(part => part.Code, StringComparer.Ordinal)];
        var blocked = DeleteBlock(site, item.Code, isSuperAdmin, [.. usedBy.Select(part => part.Code)], await UsedByPricesAsync(db, id, cancellationToken));
        var isProtected = CatalogRules.IsProtected(item.Code);
        return new CatalogDetail(
            site.Schema(),
            item.Id,
            item.Code,
            item.Name,
            item.Description,
            item.Category,
            item.UnitType.ToString(),
            item.UnitLabel,
            item.Price,
            item.ThresholdAmount,
            item.MaterialCost,
            item.CostUnitType?.ToString(),
            item.LaborHours,
            item.PurchaseUrl,
            item.IsActive,
            item.SortOrder,
            isProtected,
            isProtected ? CatalogRules.ProtectedReason : null,
            DatabaseSeed.IsSeededCatalogCode(site, item.Code),
            blocked is null,
            blocked,
            parts,
            usedBy,
            UnitTypeNames(),
            item.CreatedAt,
            item.UpdatedAt);
    }

    private static async Task<CatalogListView> ReadListAsync(
        BusinessDbContext db,
        Site site,
        CatalogListQuery query,
        bool isSuperAdmin,
        CancellationToken cancellationToken)
    {
        var categories = await db.CatalogItems.AsNoTracking().Select(item => item.Category).Distinct().ToListAsync(cancellationToken);

        var items = db.CatalogItems.AsNoTracking();
        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            items = items.Where(item => EF.Functions.ILike(item.Name, pattern, "\\") || EF.Functions.ILike(item.Code, pattern, "\\"));
        }

        if (query.Category is { } category)
        {
            var exact = AdminText.EscapeLike(category);
            items = items.Where(item => EF.Functions.ILike(item.Category, exact, "\\"));
        }

        items = query.Active switch
        {
            CatalogActiveFilter.On => items.Where(item => item.IsActive),
            CatalogActiveFilter.Off => items.Where(item => !item.IsActive),
            _ => items,
        };

        var rows = await items.ToListAsync(cancellationToken);
        var counts = await db.CatalogItemComponents
            .AsNoTracking()
            .GroupBy(part => part.ParentId)
            .Select(group => new { Id = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Id, group => group.Count, cancellationToken);
        var uses = await (
            from part in db.CatalogItemComponents.AsNoTracking()
            join parent in db.CatalogItems.AsNoTracking() on part.ParentId equals parent.Id
            select new { part.ComponentId, parent.Code })
            .ToListAsync(cancellationToken);
        var usedBy = uses.GroupBy(use => use.ComponentId).ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(use => use.Code)]);
        var priceUses = await (
            from part in db.VehiclePriceParts.AsNoTracking()
            join price in db.VehiclePrices.AsNoTracking() on part.VehiclePriceId equals price.Id
            select new { part.CatalogItemId, price.Make, price.Model, price.YearFrom, price.YearTo, price.Service, price.Id })
            .ToListAsync(cancellationToken);
        var usedByPrices = priceUses
            .GroupBy(use => use.CatalogItemId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)PriceNames(group.Select(use => (use.Make, use.Model, use.YearFrom, use.YearTo, use.Service, use.Id))));

        var listed = rows
            .OrderBy(item => item.Category, StringComparer.Ordinal)
            .ThenBy(item => item.SortOrder)
            .ThenBy(item => item.Code, StringComparer.Ordinal)
            .Select(item => new CatalogListItem(
                item.Id,
                item.Code,
                item.Name,
                item.Category,
                item.UnitType.ToString(),
                item.UnitLabel,
                item.Price,
                item.IsActive,
                item.SortOrder,
                CatalogRules.IsProtected(item.Code),
                DatabaseSeed.IsSeededCatalogCode(site, item.Code),
                DeleteBlock(site, item.Code, isSuperAdmin, usedBy.GetValueOrDefault(item.Id) ?? [], usedByPrices.GetValueOrDefault(item.Id) ?? []) is null,
                counts.GetValueOrDefault(item.Id),
                item.UpdatedAt))
            .ToList();
        return new CatalogListView(site.Schema(), listed, [.. categories.Order(StringComparer.Ordinal)], UnitTypeNames());
    }

    private static Task<List<string>> UsedByAsync(BusinessDbContext db, Guid id, CancellationToken cancellationToken) =>
        (from part in db.CatalogItemComponents.AsNoTracking()
         where part.ComponentId == id
         join parent in db.CatalogItems.AsNoTracking() on part.ParentId equals parent.Id
         orderby parent.Code
         select parent.Code)
        .ToListAsync(cancellationToken);

    // ---- rules and small helpers ----

    // Why an item cannot be deleted by this user, or null when it can. The one copy: the list's flag, the detail's reason and the
    // delete's refusal all ask it.
    internal static string? DeleteBlock(
        Site site,
        string code,
        bool isSuperAdmin,
        IReadOnlyList<string> usedBy,
        IReadOnlyList<string> usedByPrices)
    {
        if (!isSuperAdmin)
        {
            return "Only a superadmin can delete catalog items.";
        }

        if (CatalogRules.IsProtected(code))
        {
            return CatalogRules.ProtectedDelete;
        }

        if (DatabaseSeed.IsSeededCatalogCode(site, code))
        {
            return CatalogRules.SeededDelete;
        }

        if (usedBy.Count > 0)
        {
            var ordered = usedBy.Order(StringComparer.Ordinal).ToList();
            var names = string.Join(", ", ordered.Take(5));
            var more = ordered.Count > 5 ? $" and {(ordered.Count - 5).ToString(CultureInfo.InvariantCulture)} more" : "";
            return $"{names}{more} {(ordered.Count == 1 ? "has" : "have")} this item as a part. Remove it from the parts list first.";
        }

        // The car site's vehicle price list names catalog items as parts (ON DELETE RESTRICT), so an item a price uses stays until it
        // is taken off that price.
        if (usedByPrices.Count > 0)
        {
            var names = string.Join(", ", usedByPrices.Take(5));
            var more = usedByPrices.Count > 5 ? $" and {(usedByPrices.Count - 5).ToString(CultureInfo.InvariantCulture)} more" : "";
            return $"The vehicle {(usedByPrices.Count == 1 ? "price" : "prices")} {names}{more} {(usedByPrices.Count == 1 ? "uses" : "use")} this item as a part. Remove it from {(usedByPrices.Count == 1 ? "that price" : "those prices")} first.";
        }

        return null;
    }

    // The vehicle prices that name this item as a part, as the admin reads them ("2018-2022 Honda Civic (Car audio)"), in a
    // stable order. Read after the parts lock in a delete, so a save of a price that started earlier has committed.
    private static async Task<List<string>> UsedByPricesAsync(BusinessDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var rows = await (
            from part in db.VehiclePriceParts.AsNoTracking()
            where part.CatalogItemId == id
            join price in db.VehiclePrices.AsNoTracking() on part.VehiclePriceId equals price.Id
            select new { price.Make, price.Model, price.YearFrom, price.YearTo, price.Service, price.Id })
            .ToListAsync(cancellationToken);
        return PriceNames(rows.Select(row => (row.Make, row.Model, row.YearFrom, row.YearTo, row.Service, row.Id)));
    }

    private static List<string> PriceNames(IEnumerable<(string Make, string Model, int YearFrom, int YearTo, string Service, Guid Id)> rows) =>
    [
        .. rows
            .OrderBy(row => row.Make, StringComparer.Ordinal)
            .ThenBy(row => row.Model, StringComparer.Ordinal)
            .ThenBy(row => row.Service, StringComparer.Ordinal)
            .ThenBy(row => row.YearFrom)
            .ThenBy(row => row.Id)
            .Select(row => VehiclePricing.Describe(row.YearFrom, row.YearTo, row.Make, row.Model, CarOptions.Instance.Quote.Services.LabelOf(row.Service) ?? row.Service)),
    ];

    // The names of the fields whose value the edit changes, in the form's order.
    private static List<string> ChangedFields(CatalogItem current, CatalogFields next)
    {
        var changed = new List<string>();
        void Check<T>(string name, T before, T after)
        {
            if (!EqualityComparer<T>.Default.Equals(before, after))
            {
                changed.Add(name);
            }
        }

        Check("name", current.Name, next.Name);
        Check("description", current.Description, next.Description);
        Check("category", current.Category, next.Category);
        Check("unitType", current.UnitType, next.UnitType);
        Check("unitLabel", current.UnitLabel, next.UnitLabel);
        Check("price", current.Price, next.Price);
        Check("thresholdAmount", current.ThresholdAmount, next.ThresholdAmount);
        Check("materialCost", current.MaterialCost, next.MaterialCost);
        Check("costUnitType", current.CostUnitType, next.CostUnitType);
        Check("laborHours", current.LaborHours, next.LaborHours);
        Check("purchaseUrl", current.PurchaseUrl, next.PurchaseUrl);
        Check("sortOrder", current.SortOrder, next.SortOrder);
        return changed;
    }

    private static IReadOnlyList<string> UnitTypeNames() => [.. CatalogRules.EditableUnitTypes.Select(type => type.ToString())];

    // Held until the transaction ends: two saves of a site's parts lists take turns.
    internal static Task LockPartsAsync(BusinessDbContext db, Site site, CancellationToken cancellationToken)
    {
        var key = $"{site.Schema()}:catalog-parts";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    // A part row that points at a missing item (23503), or an item that a part row still points at (23001: the keys are
    // ON DELETE RESTRICT, which Postgres reports as a restrict violation, not as a foreign key violation). The error may be
    // wrapped, so the whole chain is read.
    internal static bool IsForeignKeyViolation(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            if (e is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSuperAdmin(HttpContext http) => http.User.IsInRole(AdminRoles.SuperAdmin);

    internal static (string Actor, string Ip) Who(HttpContext http) =>
        (http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous, http.GetClientIp().ToString());

    // The id is a hyphenated GUID that is not all zeros (anything else cannot name a row), and the site is lan or car.
    internal static bool TryRoute(string site, string id, out Site parsed, out Guid itemId)
    {
        itemId = Guid.Empty;
        return BusinessSites.TryParse(site, out parsed)
            && Guid.TryParseExact(id, "D", out itemId)
            && itemId != Guid.Empty;
    }

    private static IResult CodeTaken() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["That code is already used by another item."] });

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);
}
