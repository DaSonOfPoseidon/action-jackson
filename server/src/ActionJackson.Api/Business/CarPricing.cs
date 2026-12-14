using System.Linq.Expressions;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Business;

// Reads what the car site's instant price needs and asks Core's VehiclePricing (the one decision; the amounts are
// QuoteCalculator's). The calculate endpoint and the create of a quote both come here, so a quote is stored with the price the
// customer was shown for the same input and data. Read-only: it takes no lock. Everything is read through the car site's own
// context, the labor rate (core.settings, the same database) included, so one repeatable-read snapshot can cover it all.
internal static class CarPricing
{
    // The price of a car quote for this vehicle, services and equipment answer, or a request (not priced) when the list does not
    // cover all of it. Nothing it cannot price is an error. The vehicle's make and model are matched by VehicleKey. The decision is
    // Core's (CarQuotePricing, which the edge's offline answer calls too); this reads the data it asks for.
    public static Task<VehiclePriceResult> PriceAsync(
        BusinessDbContext db,
        int year,
        string make,
        string model,
        IReadOnlyList<string> services,
        string equipment,
        CancellationToken cancellationToken) =>
        CarQuotePricing.PriceAsync(year, make, model, services, equipment, (makeKey, modelKey, token) => LoadAsync(db, makeKey, modelKey, token), cancellationToken);

    // What CarQuotePricing asks for: the entries of the make and model and the labor rate.
    internal static async Task<(IReadOnlyList<VehiclePriceEntry> Entries, decimal? Rate)> LoadAsync(
        BusinessDbContext db,
        string makeKey,
        string modelKey,
        CancellationToken cancellationToken)
    {
        var (entries, rate) = await ReadAsync(db, makeKey, modelKey, cancellationToken);
        return (entries, rate);
    }

    // The entries of the make and model and the labor rate, as one picture. Standing alone it is one repeatable-read snapshot. A
    // caller already in a transaction (the quote's create, which is read committed) reads in that one, where each statement may see
    // a different commit, so there the rate is read on both sides of the entries and the read is repeated while it changed. A rate
    // that will not settle in three tries is used as last read: the stored quote is only a request the admin reviews.
    private static Task<(List<VehiclePriceEntry> Entries, decimal? Rate)> ReadAsync(
        BusinessDbContext db,
        string makeKey,
        string modelKey,
        CancellationToken cancellationToken)
    {
        var joined = db.Database.CurrentTransaction is not null;
        return ReadSnapshot.ExecuteAsync(
            db,
            async token =>
            {
                var rate = await LaborRateAsync(db, Site.Car, token);
                var entries = await LoadEntriesAsync(db, makeKey, modelKey, token);
                for (var attempt = 0; joined && attempt < 3; attempt++)
                {
                    var after = await LaborRateAsync(db, Site.Car, token);
                    if (after == rate)
                    {
                        break;
                    }

                    rate = after;
                    entries = await LoadEntriesAsync(db, makeKey, modelKey, token);
                }

                return (entries, rate);
            },
            cancellationToken);
    }

    // The car site's labor rate from core.settings, or null when there is none or it is not usable (the one reading the admin's
    // builder and settings page use). Read through the car context, so it is in that context's transaction or snapshot: the core
    // schema is in the same database.
    public static async Task<decimal?> LaborRateAsync(BusinessDbContext db, Site site, CancellationToken cancellationToken) =>
        LaborRate.FromSettings(await SettingsTextAsync(db, site, cancellationToken));

    // The site's settings row as text (what LaborRate.FromSettings and CarInstallLength.BaseMinutes read), or null when it has none.
    public static async Task<string?> SettingsTextAsync(BusinessDbContext db, Site site, CancellationToken cancellationToken)
    {
        var rows = await db.Database
            .SqlQuery<string>($"""SELECT data::text AS "Value" FROM core.settings WHERE site = {site.Schema()}""")
            .ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    // The entries of the make and model with only what the install's length asks: the service, the years, whether it is active and
    // the adjustment (no parts, no labor hours). Whether an entry can be priced does not matter to its time.
    public static async Task<List<VehiclePriceEntry>> LoadAdjustmentsAsync(
        BusinessDbContext db,
        string makeKey,
        string modelKey,
        CancellationToken cancellationToken)
    {
        var rows = await db.VehiclePrices
            .AsNoTracking()
            .Where(price => price.MakeKey == makeKey && price.ModelKey == modelKey)
            .Select(price => new { price.Id, price.Service, price.YearFrom, price.YearTo, price.IsActive, price.InstallMinutesAdjust })
            .ToListAsync(cancellationToken);
        return
        [
            .. rows.Select(row => new VehiclePriceEntry(row.Id, row.Service, row.YearFrom, row.YearTo, 0m, row.IsActive, [], row.InstallMinutesAdjust)),
        ];
    }

    // Every entry of the make and model (active or not), each with its parts and their catalog items, in ONE statement: a statement
    // sees one snapshot, so an admin's save of a price cannot be read half old and half new.
    private static async Task<List<VehiclePriceEntry>> LoadEntriesAsync(
        BusinessDbContext db,
        string makeKey,
        string modelKey,
        CancellationToken cancellationToken)
    {
        var rows = await LoadKeyedEntriesAsync(db, price => price.MakeKey == makeKey && price.ModelKey == modelKey, cancellationToken);
        return [.. rows.Select(row => row.Entry)];
    }

    // The entries a predicate on the row picks (the make and model's, or every one for the offline snapshot), each with the keys
    // of its make and model, in the order of those keys, the service, the first year and the id. The one projection of an entry
    // with its parts: the price and the snapshot both read it here. One statement, as above.
    internal static async Task<List<KeyedVehiclePrice>> LoadKeyedEntriesAsync(
        BusinessDbContext db,
        Expression<Func<VehiclePrice, bool>> filter,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from price in db.VehiclePrices.AsNoTracking().Where(filter)
            from part in db.VehiclePriceParts.AsNoTracking().Where(p => p.VehiclePriceId == price.Id).DefaultIfEmpty()
            from item in db.CatalogItems.AsNoTracking().Where(i => i.Id == part.CatalogItemId).DefaultIfEmpty()
            select new
            {
                price.Id,
                price.MakeKey,
                price.ModelKey,
                price.Service,
                price.YearFrom,
                price.YearTo,
                price.LaborHours,
                price.IsActive,
                price.InstallMinutesAdjust,
                ItemId = (Guid?)item.Id,
                Code = item.Code,
                Name = item.Name,
                Category = item.Category,
                UnitLabel = item.UnitLabel,
                Price = (decimal?)item.Price,
                UnitType = (CatalogUnitType?)item.UnitType,
                ItemActive = (bool?)item.IsActive,
                Quantity = (decimal?)part.Quantity,
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows
                .GroupBy(row => row.Id)
                .Select(group =>
                {
                    var first = group.First();
                    var parts = group
                        .Where(row => row.ItemId is not null)
                        .Select(row => new VehiclePriceItem(
                            new BuilderItem(row.ItemId!.Value, row.Code, row.Name, row.Category, row.UnitLabel, row.Price!.Value, row.UnitType!.Value, row.ItemActive!.Value),
                            row.Quantity!.Value))
                        .ToList();
                    return new KeyedVehiclePrice(
                        first.MakeKey,
                        first.ModelKey,
                        new VehiclePriceEntry(first.Id, first.Service, first.YearFrom, first.YearTo, first.LaborHours, first.IsActive, parts, first.InstallMinutesAdjust));
                })
                .OrderBy(entry => entry.MakeKey, StringComparer.Ordinal)
                .ThenBy(entry => entry.ModelKey, StringComparer.Ordinal)
                .ThenBy(entry => entry.Entry.Service, StringComparer.Ordinal)
                .ThenBy(entry => entry.Entry.YearFrom)
                .ThenBy(entry => entry.Entry.Id),
        ];
    }
}

// A vehicle price entry with the keys of its make and model (VehicleKey).
internal sealed record KeyedVehiclePrice(string MakeKey, string ModelKey, VehiclePriceEntry Entry);
