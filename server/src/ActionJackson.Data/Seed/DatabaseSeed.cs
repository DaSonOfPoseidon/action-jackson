using System.Text.Json;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Seed;

// Fills a fresh database with what the business needs to start: the lan catalog, the lan and car opening hours, the
// labor rates and the two admin roles.
// It only ever inserts. A row that exists is left alone, so an admin's edits survive every restart.
public static class DatabaseSeed
{
    // Held for the length of a seed transaction, so two API instances starting at once take turns.
    private const long AdvisoryLockKey = 0x41_4A_53_45_45_44; // "AJSEED"

    public static async Task SeedAsync(CoreDbContext core, LanDbContext lan, CancellationToken cancellationToken = default) =>
        await SeedAsync(core, lan, LanCatalog.Load(), cancellationToken);

    public static async Task SeedAsync(
        CoreDbContext core,
        LanDbContext lan,
        LanCatalog catalog,
        CancellationToken cancellationToken = default)
    {
        await SeedCatalogAsync(lan, catalog, cancellationToken);
        await SeedAvailabilityAsync(lan, cancellationToken);
        await SeedSettingsAsync(core, catalog, cancellationToken);
        await SeedRolesAsync(core, cancellationToken);
    }

    // The car opening hours: lan's, in the car schema's own table and only into an empty one. Called once at startup,
    // after the migrations.
    public static Task SeedCarAvailabilityAsync(CarDbContext car, CancellationToken cancellationToken = default) =>
        SeedAvailabilityAsync(car, cancellationToken);

    // The opening hours of a business site, only into its empty table: every day from 08:00 to 18:00, a start every
    // hour, which is what the legacy API allowed (its last start was 18:00, on any weekday). Rules an admin changed
    // or removed one by one are never put back. Removing every rule is not a way to close the business:
    // the empty table is seeded again at the next start, so closed days are blackout dates. Car has the same hours as
    // lan, each in its own schema. No blackout dates are seeded.
    private static async Task SeedAvailabilityAsync(BusinessDbContext db, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", cancellationToken);

        if (!await db.AvailabilityRules.AnyAsync(cancellationToken))
        {
            for (short day = 0; day <= 6; day++)
            {
                db.AvailabilityRules.Add(new AvailabilityRule
                {
                    DayOfWeek = day,
                    Opens = new TimeOnly(8, 0),
                    Closes = new TimeOnly(18, 0),
                    SlotMinutes = 60,
                });
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static readonly Lazy<IReadOnlySet<string>> LanCodes = new(() =>
        LanCatalog.Load().Items.Select(item => item.Code).ToHashSet(StringComparer.Ordinal));

    // The codes the seeder puts back at every start when they are missing: the embedded file's, for lan. Car has no catalog items
    // yet. The one list the seeder and the admin's catalog editor share, so an item the seeder would bring back is never deleted.
    public static bool IsSeededCatalogCode(Site site, string code) => site == Site.Lan && LanCodes.Value.Contains(code);

    // Each catalog item is inserted only if its code is missing. The bill of materials is added only
    // for the items inserted now, so a component an admin removed from an existing item stays removed.
    private static async Task SeedCatalogAsync(LanDbContext lan, LanCatalog catalog, CancellationToken cancellationToken)
    {
        await using var transaction = await lan.Database.BeginTransactionAsync(cancellationToken);
        await lan.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", cancellationToken);

        var existing = await lan.CatalogItems.Select(item => item.Code).ToListAsync(cancellationToken);
        var known = existing.ToHashSet(StringComparer.Ordinal);
        var added = new List<(LanCatalog.Item Source, CatalogItem Row)>();
        foreach (var source in catalog.Items.Where(item => !known.Contains(item.Code)))
        {
            var row = new CatalogItem
            {
                Code = source.Code,
                Name = source.Name,
                Description = source.Description,
                Category = source.Category,
                UnitType = source.UnitType,
                UnitLabel = source.UnitLabel,
                Price = source.Price,
                ThresholdAmount = source.ThresholdAmount,
                MaterialCost = source.MaterialCost,
                CostUnitType = source.CostUnitType,
                LaborHours = source.LaborHours,
                PurchaseUrl = source.PurchaseUrl,
                IsActive = source.IsActive,
                SortOrder = source.SortOrder,
            };
            lan.CatalogItems.Add(row);
            added.Add((source, row));
        }

        if (added.Count > 0)
        {
            await lan.SaveChangesAsync(cancellationToken);

            var ids = await lan.CatalogItems.ToDictionaryAsync(item => item.Code, item => item.Id, cancellationToken);
            foreach (var (source, row) in added)
            {
                foreach (var component in source.Components)
                {
                    lan.CatalogItemComponents.Add(new CatalogItemComponent
                    {
                        ParentId = row.Id,
                        ComponentId = ids[component.Code],
                        Quantity = component.Quantity,
                    });
                }
            }

            await lan.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    // A settings row for each business site, with the labor rate, only if it has none.
    private static async Task SeedSettingsAsync(CoreDbContext core, LanCatalog catalog, CancellationToken cancellationToken)
    {
        await using var transaction = await core.Database.BeginTransactionAsync(cancellationToken);
        await core.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", cancellationToken);

        var data = JsonSerializer.Serialize(new Dictionary<string, decimal> { ["laborRate"] = catalog.LaborRate });
        var have = await core.Settings.Select(setting => setting.Site).ToListAsync(cancellationToken);
        foreach (var site in BusinessSites.All.Where(site => !have.Contains(site)))
        {
            core.Settings.Add(new Setting { Site = site, Data = data });
        }

        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // The admin roles, each inserted only if no role has its normalized name. Identity normalizes with
    // ToUpperInvariant, so a role made here and one made by RoleManager are the same row.
    private static async Task SeedRolesAsync(CoreDbContext core, CancellationToken cancellationToken)
    {
        await using var transaction = await core.Database.BeginTransactionAsync(cancellationToken);
        await core.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", cancellationToken);

        var have = await core.Roles.Select(role => role.NormalizedName).ToListAsync(cancellationToken);
        foreach (var name in AdminRoles.All.Where(name => !have.Contains(name.ToUpperInvariant())))
        {
            core.Roles.Add(new IdentityRole<Guid>
            {
                Id = Guid.CreateVersion7(),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
            });
        }

        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
