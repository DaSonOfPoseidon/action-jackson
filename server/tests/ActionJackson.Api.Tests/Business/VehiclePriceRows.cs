using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Business;

// Rows of the car vehicle price list, made straight in the database (never through the API), for the public and the admin tests.
internal static class VehiclePriceRows
{
    public static string Name(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..14];

    // A catalog item of the car site, a code of its own.
    public static async Task<CatalogItem> ItemAsync(
        TestDatabase database,
        decimal price = 100m,
        bool active = true,
        CatalogUnitType unitType = CatalogUnitType.PerUnit,
        string? code = null,
        bool lan = false)
    {
        await using BusinessDbContext car = lan ? database.Lan() : database.Car();
        var item = new CatalogItem
        {
            Code = code ?? $"V{Guid.NewGuid():N}"[..13].ToUpperInvariant(),
            Name = "A vehicle part",
            Description = "",
            Category = "Vehicle",
            UnitType = unitType,
            UnitLabel = "each",
            Price = price,
            IsActive = active,
        };
        car.CatalogItems.Add(item);
        await car.SaveChangesAsync();
        return item;
    }

    // A price of the car site. The make and model are keyed as the API keys them.
    public static async Task<VehiclePrice> PriceAsync(
        TestDatabase database,
        string make,
        string model,
        string service = "car-audio",
        int from = 2018,
        int to = 2022,
        decimal hours = 0m,
        bool active = true,
        bool lan = false,
        params (CatalogItem Item, decimal Quantity)[] parts)
    {
        await using BusinessDbContext db = lan ? database.Lan() : database.Car();
        var price = new VehiclePrice
        {
            Make = make,
            Model = model,
            MakeKey = VehicleKey.Normalize(make),
            ModelKey = VehicleKey.Normalize(model),
            YearFrom = from,
            YearTo = to,
            Service = service,
            LaborHours = hours,
            IsActive = active,
            CreatedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
        };
        db.VehiclePrices.Add(price);
        await db.SaveChangesAsync();
        foreach (var (item, quantity) in parts)
        {
            db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = quantity });
        }

        await db.SaveChangesAsync();
        return price;
    }

    // The car site's labor rate in core.settings: null removes it (no rate).
    public static async Task SetRateAsync(TestDatabase database, decimal? rate)
    {
        await using var core = database.Core();
        var row = await core.Settings.SingleOrDefaultAsync(setting => setting.Site == Site.Car);
        var json = rate is null ? "{}" : $$"""{"laborRate": {{rate.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}""";
        if (row is null)
        {
            core.Settings.Add(new Setting { Site = Site.Car, Data = json });
        }
        else
        {
            row.Data = json;
        }

        await core.SaveChangesAsync();
    }

    // The car site's settings row as the given JSON text, whole (what a test needs it to be, whatever an earlier test of the class left).
    public static async Task SetSettingsAsync(TestDatabase database, string json)
    {
        await using var core = database.Core();
        var row = await core.Settings.SingleOrDefaultAsync(setting => setting.Site == Site.Car);
        if (row is null)
        {
            core.Settings.Add(new Setting { Site = Site.Car, Data = json });
        }
        else
        {
            row.Data = json;
        }

        await core.SaveChangesAsync();
    }

    // An entry's install time adjustment, set directly.
    public static async Task AdjustAsync(TestDatabase database, VehiclePrice price, int minutes)
    {
        await using var car = database.Car();
        await car.VehiclePrices.Where(row => row.Id == price.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.InstallMinutesAdjust, minutes));
    }
}
