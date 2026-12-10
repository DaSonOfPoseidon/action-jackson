using ActionJackson.Api.Business;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Admin;

// One row of the list: enough to find an entry and see what it is.
public sealed record VehiclePriceListItem(
    Guid Id,
    string Make,
    string Model,
    int YearFrom,
    int YearTo,
    string Service,
    string ServiceLabel,
    decimal LaborHours,
    int InstallMinutesAdjust,
    int PartCount,
    bool IsActive,
    DateTimeOffset UpdatedAt);

// Cut at VehiclePriceRules.MaxListed, and says so.
public sealed record VehiclePriceListView(IReadOnlyList<VehiclePriceListItem> Items, bool Truncated);

// A part as the editor shows it: the catalog item (code, name, price now) and how many. IsLineable is false for an item that is
// turned off (or a deposit), which stops the entry from pricing.
public sealed record VehiclePricePartView(
    Guid CatalogItemId,
    string Code,
    string Name,
    decimal UnitPrice,
    decimal Quantity,
    bool IsActive,
    bool IsLineable);

// Priceable says whether the entry would price a quote now, and Reason why not (the one rule, Core's VehiclePricing.Problem).
// LaborRate is the car site's rate now, null when it has none.
public sealed record VehiclePriceDetail(
    Guid Id,
    string Make,
    string Model,
    int YearFrom,
    int YearTo,
    string Service,
    string ServiceLabel,
    decimal LaborHours,
    int InstallMinutesAdjust,
    bool IsActive,
    IReadOnlyList<VehiclePricePartView> Parts,
    decimal? LaborRate,
    bool Priceable,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

// The admin's view of the car site's vehicle price list: for a make and model, a range of model years and a service, the catalog
// parts and the labor hours that price a customer's car quote at once (Core's VehiclePricing, through QuoteCalculator). The
// route names one site and it is exactly car (lan has the table, empty and unused: its routes are a 404, as is any other value);
// the id, every query value and every body are untrusted, and every query goes through the car context.
//
// Every write is one transaction across the car schema and core, takes the site's vehicle-prices lock first and lands only while
// the entry is still the one the admin saw (its updated_at, which every write moves). The entries of one make, model and service
// never overlap (no constraint can say so without btree_gist, so the check is made under that lock, active or not). A write that
// names catalog items takes the catalog's parts lock too, SECOND: the catalog's delete takes only that one, so the one lock
// order is vehicle-prices, then catalog-parts, and a delete and a save take turns (a delete that waits finds the part and is a
// 409; a save that waits finds the item gone and is a 400). No email is queued for any of it.
public sealed class VehiclePriceAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    TimeProvider clock)
{
    private const string NotFoundSentence = "There is no such vehicle price.";
    private const string ChangedSentence = "This price changed since you opened it; reload it.";

    public async Task<IResult> ListAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, out var parsedSite))
        {
            return NotFound();
        }

        var query = http.Request.Query;
        var errors = VehiclePriceListQueryValidator.Validate(
            query["q"].ToString(),
            query["service"].ToString(),
            query["active"].ToString(),
            CarOptions.Instance,
            out var parsed);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        return Results.Json(await ReadListAsync(db, parsed!, cancellationToken));
    }

    public async Task<IResult> GetAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var priceId))
        {
            return NotFound();
        }

        var detail = await FindAsync(parsedSite, priceId, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    public async Task<IResult> CreateAsync(string site, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, out var parsedSite))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<VehiclePriceInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = CatalogAdmin.Who(http);
        var created = Guid.Empty;
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            async token =>
            {
                var (result, id) = await InsertAsync(db, parsedSite, input, actor, ip, token);
                created = id;
                return result;
            },
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        var detail = await FindAsync(parsedSite, created, cancellationToken);
        return detail is null
            ? NotFound()
            : Results.Created($"/api/admin/{parsedSite.Schema()}/vehicle-prices/{created}", detail);
    }

    public async Task<IResult> PutAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var priceId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<VehiclePriceInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = CatalogAdmin.Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => UpdateAsync(db, parsedSite, priceId, input, actor, ip, token),
            cancellationToken);
        return refusal ?? await DetailResultAsync(parsedSite, priceId, cancellationToken);
    }

    public async Task<IResult> PatchActiveAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var priceId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<VehiclePriceActiveInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = VehiclePriceActiveValidator.Validate(input, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = CatalogAdmin.Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => SetActiveAsync(db, parsedSite, priceId, request!, actor, ip, token),
            cancellationToken);
        return refusal ?? await DetailResultAsync(parsedSite, priceId, cancellationToken);
    }

    public async Task<IResult> DeleteAsync(string site, string id, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryRoute(site, id, out var parsedSite, out var priceId))
        {
            return NotFound();
        }

        var (input, failure) = await JsonBody.ReadAsync<VehiclePriceDeleteInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = VehiclePriceDeleteValidator.Validate(input, out var expected);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var db = SiteDbContexts.For(services, parsedSite);
        var (actor, ip) = CatalogAdmin.Who(http);
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            token => RemoveAsync(db, parsedSite, priceId, expected!.Value, actor, ip, token),
            cancellationToken);
        return refusal ?? Results.NoContent();
    }

    // ---- inside a transaction: each returns the refusal, or null once it has written (or had nothing to write) ----

    private async Task<(IResult? Refusal, Guid Id)> InsertAsync(
        BusinessDbContext db,
        Site site,
        VehiclePriceInput? input,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        // The one lock order of the list: the prices' lock, then the catalog's parts lock (the catalog's delete takes only the
        // second). Held to the end of the transaction. The catalog and the overlap are read after both.
        await LockPricesAsync(db, site, cancellationToken);
        await CatalogAdmin.LockPartsAsync(db, site, cancellationToken);

        var catalog = await ReadCatalogAsync(db, cancellationToken);
        var errors = VehiclePriceValidator.Validate(input, CarOptions.Instance, NewestModelYear(), catalog, requireVersion: false, out var request);
        if (!errors.IsValid)
        {
            return (Results.ValidationProblem(errors.ToDictionary()), Guid.Empty);
        }

        var fields = request!.Fields;
        if (await OverlapAsync(db, fields, except: null, cancellationToken) is { } overlap)
        {
            return (overlap, Guid.Empty);
        }

        var now = clock.GetUtcNow();
        var row = new VehiclePrice
        {
            Make = fields.Make,
            Model = fields.Model,
            MakeKey = fields.MakeKey,
            ModelKey = fields.ModelKey,
            YearFrom = fields.YearFrom,
            YearTo = fields.YearTo,
            Service = fields.Service,
            LaborHours = fields.LaborHours,
            InstallMinutesAdjust = fields.InstallMinutesAdjust,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.VehiclePrices.Add(row);
        foreach (var part in fields.Parts)
        {
            db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = row.Id, CatalogItemId = part.CatalogItemId, Quantity = part.Quantity });
        }

        await SaveAsync(db, cancellationToken);
        await audit.WriteForSiteAsync(
            site,
            AuditActions.VehiclePriceCreate,
            AuditActions.VehiclePriceEntity,
            row.Id.ToString(),
            actor,
            ip,
            AuditData(fields),
            cancellationToken);
        return (null, row.Id);
    }

    private async Task<IResult?> UpdateAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        VehiclePriceInput? input,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        await LockPricesAsync(db, site, cancellationToken);
        await CatalogAdmin.LockPartsAsync(db, site, cancellationToken);

        var current = await db.VehiclePrices.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var catalog = await ReadCatalogAsync(db, cancellationToken);
        var errors = VehiclePriceValidator.Validate(input, CarOptions.Instance, NewestModelYear(), catalog, requireVersion: true, out var request);
        if (!errors.IsValid)
        {
            return Results.ValidationProblem(errors.ToDictionary());
        }

        var expectedAt = request!.ExpectedUpdatedAt!.Value.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var fields = request.Fields;
        if (await OverlapAsync(db, fields, except: id, cancellationToken) is { } overlap)
        {
            return overlap;
        }

        var existing = await db.VehiclePriceParts.AsNoTracking().Where(part => part.VehiclePriceId == id).ToListAsync(cancellationToken);
        var sameParts = existing.Count == fields.Parts.Count
            && fields.Parts.All(line => existing.Any(part => part.CatalogItemId == line.CatalogItemId && part.Quantity == line.Quantity));
        if (sameParts
            && current.Make == fields.Make
            && current.Model == fields.Model
            && current.YearFrom == fields.YearFrom
            && current.YearTo == fields.YearTo
            && current.Service == fields.Service
            && current.LaborHours == fields.LaborHours
            && current.InstallMinutesAdjust == fields.InstallMinutesAdjust)
        {
            return null;
        }

        var now = AdminWrite.Stepped(clock.GetUtcNow(), current.UpdatedAt);
        var rows = await db.VehiclePrices
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Make, fields.Make)
                    .SetProperty(row => row.Model, fields.Model)
                    .SetProperty(row => row.MakeKey, fields.MakeKey)
                    .SetProperty(row => row.ModelKey, fields.ModelKey)
                    .SetProperty(row => row.YearFrom, fields.YearFrom)
                    .SetProperty(row => row.YearTo, fields.YearTo)
                    .SetProperty(row => row.Service, fields.Service)
                    .SetProperty(row => row.LaborHours, fields.LaborHours)
                    .SetProperty(row => row.InstallMinutesAdjust, fields.InstallMinutesAdjust)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        // The whole parts list goes and comes back, in this transaction.
        await db.VehiclePriceParts.Where(part => part.VehiclePriceId == id).ExecuteDeleteAsync(cancellationToken);
        foreach (var part in fields.Parts)
        {
            db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = id, CatalogItemId = part.CatalogItemId, Quantity = part.Quantity });
        }

        await SaveAsync(db, cancellationToken);
        await audit.WriteForSiteAsync(
            site,
            AuditActions.VehiclePriceUpdate,
            AuditActions.VehiclePriceEntity,
            id.ToString(),
            actor,
            ip,
            AuditData(fields),
            cancellationToken);
        return null;
    }

    private async Task<IResult?> SetActiveAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        VehiclePriceActiveRequest request,
        string actor,
        string ip,
        CancellationToken cancellationToken)
    {
        await LockPricesAsync(db, site, cancellationToken);

        var current = await db.VehiclePrices.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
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
        var rows = await db.VehiclePrices
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.IsActive, request.IsActive).SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        var partCount = await db.VehiclePriceParts.CountAsync(part => part.VehiclePriceId == id, cancellationToken);
        await audit.WriteForSiteAsync(
            site,
            AuditActions.VehiclePriceActive,
            AuditActions.VehiclePriceEntity,
            id.ToString(),
            actor,
            ip,
            new
            {
                make = current.Make,
                model = current.Model,
                yearFrom = current.YearFrom,
                yearTo = current.YearTo,
                service = current.Service,
                partCount,
                laborHours = current.LaborHours,
                installMinutesAdjust = current.InstallMinutesAdjust,
                isActive = request.IsActive,
            },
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
        await LockPricesAsync(db, site, cancellationToken);

        var current = await db.VehiclePrices.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var expectedAt = expected.ToUniversalTime();
        if (current.UpdatedAt != expectedAt)
        {
            return Conflict(ChangedSentence);
        }

        var partCount = await db.VehiclePriceParts.CountAsync(part => part.VehiclePriceId == id, cancellationToken);

        // The parts go with the entry (ON DELETE CASCADE). Quotes keep the lines they were priced with: a quote line has no link to
        // the price list.
        var rows = await db.VehiclePrices
            .Where(row => row.Id == id && row.UpdatedAt == expectedAt)
            .ExecuteDeleteAsync(cancellationToken);
        if (rows == 0)
        {
            return Conflict(ChangedSentence);
        }

        await audit.WriteForSiteAsync(
            site,
            AuditActions.VehiclePriceDelete,
            AuditActions.VehiclePriceEntity,
            id.ToString(),
            actor,
            ip,
            new
            {
                make = current.Make,
                model = current.Model,
                yearFrom = current.YearFrom,
                yearTo = current.YearTo,
                service = current.Service,
                partCount,
                laborHours = current.LaborHours,
                installMinutesAdjust = current.InstallMinutesAdjust,
            },
            cancellationToken);
        return null;
    }

    // ---- reads ----

    private async Task<IResult> DetailResultAsync(Site site, Guid id, CancellationToken cancellationToken)
    {
        var detail = await FindAsync(site, id, cancellationToken);
        return detail is null ? NotFound() : Results.Json(detail);
    }

    // The detail is several queries (the entry, its parts with their items): one snapshot, so a change meanwhile cannot show an entry
    // that never was. The labor rate (core.settings) is read through the same context, so it is in the same snapshot.
    private async Task<VehiclePriceDetail?> FindAsync(Site site, Guid id, CancellationToken cancellationToken)
    {
        var db = SiteDbContexts.For(services, site);
        var read = await ReadSnapshot.ExecuteAsync(db, token => ReadDetailAsync(db, site, id, token), cancellationToken);
        if (read is null)
        {
            return null;
        }

        var (row, parts, rate) = read.Value;
        var entry = new VehiclePriceEntry(
            row.Id,
            row.Service,
            row.YearFrom,
            row.YearTo,
            row.LaborHours,
            row.IsActive,
            [.. parts.Select(part => new VehiclePriceItem(part.Item, part.Quantity))],
            row.InstallMinutesAdjust);
        var reason = VehiclePricing.Problem(entry, rate);
        return new VehiclePriceDetail(
            row.Id,
            row.Make,
            row.Model,
            row.YearFrom,
            row.YearTo,
            row.Service,
            ServiceLabel(row.Service),
            row.LaborHours,
            row.InstallMinutesAdjust,
            row.IsActive,
            [
                .. parts.Select(part => new VehiclePricePartView(
                    part.Item.Id,
                    part.Item.Code,
                    part.Item.Name,
                    part.Item.Price,
                    part.Quantity,
                    part.Item.IsActive,
                    part.Item.IsLineable)),
            ],
            rate,
            reason is null,
            reason,
            row.CreatedAt,
            row.UpdatedAt);
    }

    private static async Task<(VehiclePrice Row, List<VehiclePriceItem> Parts, decimal? Rate)?> ReadDetailAsync(
        BusinessDbContext db,
        Site site,
        Guid id,
        CancellationToken cancellationToken)
    {
        var row = await db.VehiclePrices.AsNoTracking().SingleOrDefaultAsync(price => price.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var parts = await (
            from part in db.VehiclePriceParts.AsNoTracking()
            where part.VehiclePriceId == id
            join item in db.CatalogItems.AsNoTracking() on part.CatalogItemId equals item.Id
            select new { item.Id, item.Code, item.Name, item.Category, item.UnitLabel, item.Price, item.UnitType, item.IsActive, part.Quantity })
            .ToListAsync(cancellationToken);
        var rate = await CarPricing.LaborRateAsync(db, site, cancellationToken);
        return (
            row,
            [
                .. parts
                    .OrderBy(part => part.Code, StringComparer.Ordinal)
                    .Select(part => new VehiclePriceItem(
                        new BuilderItem(part.Id, part.Code, part.Name, part.Category, part.UnitLabel, part.Price, part.UnitType, part.IsActive),
                        part.Quantity)),
            ],
            rate);
    }

    private static async Task<VehiclePriceListView> ReadListAsync(BusinessDbContext db, VehiclePriceListQuery query, CancellationToken cancellationToken)
    {
        var rows = db.VehiclePrices.AsNoTracking();
        if (query.Search is { } text)
        {
            // The search is text, not a pattern: %, _ and \ are escaped and so match themselves.
            var pattern = $"%{AdminText.EscapeLike(text)}%";
            rows = rows.Where(row => EF.Functions.ILike(row.Make, pattern, "\\") || EF.Functions.ILike(row.Model, pattern, "\\"));
        }

        if (query.Service is { } service)
        {
            rows = rows.Where(row => row.Service == service);
        }

        rows = query.Active switch
        {
            CatalogActiveFilter.On => rows.Where(row => row.IsActive),
            CatalogActiveFilter.Off => rows.Where(row => !row.IsActive),
            _ => rows,
        };

        // Bytewise, so the cut at the limit never depends on the database's collation.
        var found = await rows
            .OrderBy(row => EF.Functions.Collate(row.MakeKey, "C"))
            .ThenBy(row => EF.Functions.Collate(row.ModelKey, "C"))
            .ThenBy(row => EF.Functions.Collate(row.Service, "C"))
            .ThenBy(row => row.YearFrom)
            .ThenBy(row => row.Id)
            .Take(VehiclePriceRules.MaxListed + 1)
            .Select(row => new
            {
                row.Id,
                row.Make,
                row.Model,
                row.YearFrom,
                row.YearTo,
                row.Service,
                row.LaborHours,
                row.InstallMinutesAdjust,
                PartCount = db.VehiclePriceParts.Count(part => part.VehiclePriceId == row.Id),
                row.IsActive,
                row.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        var items = found
            .Take(VehiclePriceRules.MaxListed)
            .Select(row => new VehiclePriceListItem(
                row.Id,
                row.Make,
                row.Model,
                row.YearFrom,
                row.YearTo,
                row.Service,
                ServiceLabel(row.Service),
                row.LaborHours,
                row.InstallMinutesAdjust,
                row.PartCount,
                row.IsActive,
                row.UpdatedAt))
            .ToList();
        return new VehiclePriceListView(items, found.Count > VehiclePriceRules.MaxListed);
    }

    // Every catalog item of the car site, by id, for checking a part. Read after the parts lock.
    private static async Task<Dictionary<Guid, BuilderItem>> ReadCatalogAsync(BusinessDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.CatalogItems
            .AsNoTracking()
            .Select(item => new { item.Id, item.Code, item.Name, item.Category, item.UnitLabel, item.Price, item.UnitType, item.IsActive })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(
            row => row.Id,
            row => new BuilderItem(row.Id, row.Code, row.Name, row.Category, row.UnitLabel, row.Price, row.UnitType, row.IsActive));
    }

    // The entry of the same make, model and service whose years touch the new ones, active or not, other than the one being saved:
    // a 400 on yearFrom naming it. Asked under the prices' lock, so two saves cannot each pass against the other's old rows.
    private static async Task<IResult?> OverlapAsync(BusinessDbContext db, VehiclePriceFields fields, Guid? except, CancellationToken cancellationToken)
    {
        var rows = await db.VehiclePrices
            .AsNoTracking()
            .Where(row => row.MakeKey == fields.MakeKey && row.ModelKey == fields.ModelKey && row.Service == fields.Service)
            .Select(row => new { row.Id, row.Make, row.Model, row.YearFrom, row.YearTo, row.Service })
            .ToListAsync(cancellationToken);
        var entries = rows.Select(row => new VehiclePriceEntry(row.Id, row.Service, row.YearFrom, row.YearTo, 0m, true, [])).ToList();
        if (VehiclePricing.FindOverlap(entries, fields.Service, fields.YearFrom, fields.YearTo, except) is not { } hit)
        {
            return null;
        }

        var other = rows.Single(row => row.Id == hit.Id);
        var name = VehiclePricing.Describe(other.YearFrom, other.YearTo, other.Make, other.Model, ServiceLabel(other.Service));
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["yearFrom"] = [$"{name} already has a price."] });
    }

    // ---- small helpers ----

    // Held until the transaction ends: every write to the list takes turns.
    private static Task LockPricesAsync(BusinessDbContext db, Site site, CancellationToken cancellationToken)
    {
        var key = $"{site.Schema()}:vehicle-prices";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    // Saves the new rows. A part whose item was deleted since it was read is a 400, never a 500: the catalog's delete takes the
    // lock above, so this is the backstop for a writer that skips it. The error may be wrapped and may be either code (23503 for a
    // missing row, 23001 for a restrict), so the whole chain is read.
    private static async Task SaveAsync(BusinessDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (CatalogAdmin.IsForeignKeyViolation(e))
        {
            throw new AdminRefusedException(
                Results.ValidationProblem(new Dictionary<string, string[]> { ["parts"] = ["An item you chose was deleted just now. Reload the page."] }));
        }
    }

    private static object AuditData(VehiclePriceFields fields) => new
    {
        make = fields.Make,
        model = fields.Model,
        yearFrom = fields.YearFrom,
        yearTo = fields.YearTo,
        service = fields.Service,
        partCount = fields.Parts.Count,
        laborHours = fields.LaborHours,
        installMinutesAdjust = fields.InstallMinutesAdjust,
    };

    private static string ServiceLabel(string service) => CarOptions.Instance.Quote.Services.LabelOf(service) ?? service;

    // The newest model year taken: next year by the Chicago date of now.
    private int NewestModelYear() => BusinessTime.LocalDate(clock.GetUtcNow()).Year + 1;

    // Only the car site has a price list: lan has the table, empty and unused, and no route.
    internal static bool TryRoute(string site, out Site parsed) =>
        BusinessSites.TryParse(site, out parsed) && parsed == Site.Car;

    // The id is a hyphenated GUID that is not all zeros (anything else cannot name a row).
    internal static bool TryRoute(string site, string id, out Site parsed, out Guid priceId)
    {
        priceId = Guid.Empty;
        return TryRoute(site, out parsed)
            && Guid.TryParseExact(id, "D", out priceId)
            && priceId != Guid.Empty;
    }

    private static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: NotFoundSentence);

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: detail);
}
