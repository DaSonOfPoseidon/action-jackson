using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Business;

// Reads what the car site's instant price needs and asks Core's VehiclePricing (the one decision; the amounts are
// QuoteCalculator's). The calculate endpoint and the create of a quote both come here, so a quote is stored with the price the
// customer was shown for the same input and data. Read-only: it takes no lock.
internal static class CarPricing
{
    // The price of a car quote for this vehicle, services and equipment answer, or a request (not priced) when the list does not
    // cover all of it. Nothing it cannot price is an error. The vehicle's make and model are matched by VehicleKey.
    public static async Task<VehiclePriceResult> PriceAsync(
        BusinessDbContext db,
        CoreDbContext core,
        int year,
        string make,
        string model,
        IReadOnlyList<string> services,
        string equipment,
        CancellationToken cancellationToken)
    {
        var makeKey = VehicleKey.Normalize(make);
        var modelKey = VehicleKey.Normalize(model);
        if (equipment != VehiclePricing.WeSupply || makeKey.Length == 0 || modelKey.Length == 0)
        {
            return VehiclePriceResult.Request;
        }

        var entries = await LoadEntriesAsync(db, makeKey, modelKey, cancellationToken);
        if (entries.Count == 0)
        {
            return VehiclePriceResult.Request;
        }

        var rate = await LaborRateAsync(core, cancellationToken);
        return VehiclePricing.Price(year, services, equipment, entries, CarOptions.Instance.Quote.Services, rate);
    }

    // The car site's labor rate from core.settings, or null when there is none or it is not usable (the one reading the admin's
    // builder and settings page use).
    public static async Task<decimal?> LaborRateAsync(CoreDbContext core, CancellationToken cancellationToken)
    {
        var json = await core.Settings
            .AsNoTracking()
            .Where(setting => setting.Site == Site.Car)
            .Select(setting => setting.Data)
            .SingleOrDefaultAsync(cancellationToken);
        return LaborRate.FromSettings(json);
    }

    // Every entry of the make and model (active or not), each with its parts and their catalog items, in ONE statement: a statement
    // sees one snapshot, so an admin's save of a price cannot be read half old and half new.
    private static async Task<List<VehiclePriceEntry>> LoadEntriesAsync(
        BusinessDbContext db,
        string makeKey,
        string modelKey,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from price in db.VehiclePrices.AsNoTracking()
            where price.MakeKey == makeKey && price.ModelKey == modelKey
            from part in db.VehiclePriceParts.AsNoTracking().Where(p => p.VehiclePriceId == price.Id).DefaultIfEmpty()
            from item in db.CatalogItems.AsNoTracking().Where(i => i.Id == part.CatalogItemId).DefaultIfEmpty()
            select new
            {
                price.Id,
                price.Service,
                price.YearFrom,
                price.YearTo,
                price.LaborHours,
                price.IsActive,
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
            .. rows.GroupBy(row => row.Id).Select(group =>
            {
                var first = group.First();
                var parts = group
                    .Where(row => row.ItemId is not null)
                    .Select(row => new VehiclePriceItem(
                        new BuilderItem(row.ItemId!.Value, row.Code, row.Name, row.Category, row.UnitLabel, row.Price!.Value, row.UnitType!.Value, row.ItemActive!.Value),
                        row.Quantity!.Value))
                    .ToList();
                return new VehiclePriceEntry(first.Id, first.Service, first.YearFrom, first.YearTo, first.LaborHours, first.IsActive, parts);
            }),
        ];
    }
}
