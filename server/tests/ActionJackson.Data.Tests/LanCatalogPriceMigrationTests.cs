using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ActionJackson.Data.Tests;

// The MatchLanCatalogPrices migration: databases made before the lan service pages' prices were seeded get them, unless an admin
// already changed the price. Each class edits seeded rows and migrates lan by hand, so each has its own database.
internal static class LanPriceMigration
{
    public const string Previous = "20261214203413_AddOfflineRefusals";
    public const string Old = "TIMESTAMPTZ '2020-01-01 00:00:00+00'";

    // code, price the seed used to have, price the service pages advertise
    public static readonly (string Code, decimal Before, decimal After)[] Changes =
    [
        ("CAT6-RUN", 100m, 150m),
        ("CAT6A-RUN", 150m, 200m),
        ("COAX-RUN", 150m, 125m),
        ("FIBER-RUN", 150m, 300m),
        ("CAMERA-INSTALL", 50m, 150m),
    ];

    public static Task MigrateLanAsync(TestDatabase database, string? target = null) =>
        MigrateAsync(database.Lan(), target);

    private static async Task MigrateAsync(LanDbContext lan, string? target)
    {
        await using (lan)
        {
            await lan.GetService<IMigrator>().MigrateAsync(target);
        }
    }

    public static async Task<(decimal Price, bool Moved)> ReadAsync(TestDatabase database, string schema, string code)
    {
        await using var connection = await database.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT price, updated_at > {Old} FROM {schema}.catalog_items WHERE code = @code";
        command.Parameters.AddWithValue("code", code);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"{schema}.{code} is missing");
        return (reader.GetDecimal(0), reader.GetBoolean(1));
    }
}

public class LanCatalogPriceMigrationTests(EmptyTestDatabase database) : IClassFixture<EmptyTestDatabase>
{
    [DbFact]
    public async Task Rows_at_the_old_seeded_price_move_and_a_price_an_admin_changed_stays()
    {
        await database.MigrateAndSeedAsync();
        await LanPriceMigration.MigrateLanAsync(database, LanPriceMigration.Previous);

        // A database made before the fix: the old prices, an old updated_at, and one price an admin set to 99.
        await Rows.ExecuteAsync(database, $"UPDATE lan.catalog_items SET updated_at = {LanPriceMigration.Old}");
        foreach (var (code, before, _) in LanPriceMigration.Changes)
        {
            var price = code == "COAX-RUN" ? 99m : before;
            Assert.Equal(1, await Rows.ExecuteAsync(database, $"UPDATE lan.catalog_items SET price = {price}, updated_at = {LanPriceMigration.Old} WHERE code = '{code}'"));
        }

        // Car has no catalog of its own in the seed: a car row with a lan code and the old price must not move.
        await using (var car = database.Car())
        {
            car.CatalogItems.Add(new CatalogItem
            {
                Code = "CAT6-RUN",
                Name = "A car item",
                Description = "A car item",
                Category = "Parts",
                UnitLabel = "each",
                Price = 100m,
            });
            await car.SaveChangesAsync();
        }

        await Rows.ExecuteAsync(database, $"UPDATE car.catalog_items SET updated_at = {LanPriceMigration.Old}");

        await LanPriceMigration.MigrateLanAsync(database);

        foreach (var (code, _, after) in LanPriceMigration.Changes.Where(change => change.Code != "COAX-RUN"))
        {
            var (price, moved) = await LanPriceMigration.ReadAsync(database, "lan", code);
            Assert.Equal(after, price);
            Assert.True(moved, $"{code} keeps its old updated_at, so an open admin page would save the old price back");
        }

        var (coax, coaxMoved) = await LanPriceMigration.ReadAsync(database, "lan", "COAX-RUN");
        Assert.Equal(99m, coax);
        Assert.False(coaxMoved);

        var (carPrice, carMoved) = await LanPriceMigration.ReadAsync(database, "car", "CAT6-RUN");
        Assert.Equal(100m, carPrice);
        Assert.False(carMoved);

        // Nothing else in the catalog changed.
        Assert.Equal(0, await Rows.ScalarAsync<long>(database, "SELECT count(*) FROM lan.catalog_items WHERE updated_at > " + LanPriceMigration.Old + " AND code <> ALL (ARRAY['CAT6-RUN','CAT6A-RUN','COAX-RUN','FIBER-RUN','CAMERA-INSTALL'])"));
    }
}

public class LanCatalogPriceMigrationDownTests(EmptyTestDatabase database) : IClassFixture<EmptyTestDatabase>
{
    [DbFact]
    public async Task Down_restores_the_old_prices_and_up_again_ends_at_the_new_ones_even_with_a_row_missing()
    {
        await database.MigrateAndSeedAsync();

        // An admin changed COAX-RUN and deleted CAMERA-INSTALL.
        await Rows.ExecuteAsync(database, "UPDATE lan.catalog_items SET price = 99 WHERE code = 'COAX-RUN'");
        await Rows.ExecuteAsync(database, "DELETE FROM lan.catalog_items WHERE code = 'CAMERA-INSTALL'");

        await LanPriceMigration.MigrateLanAsync(database, LanPriceMigration.Previous);

        foreach (var (code, before, _) in LanPriceMigration.Changes.Where(change => change.Code is not ("COAX-RUN" or "CAMERA-INSTALL")))
        {
            Assert.Equal(before, (await LanPriceMigration.ReadAsync(database, "lan", code)).Price);
        }

        Assert.Equal(99m, (await LanPriceMigration.ReadAsync(database, "lan", "COAX-RUN")).Price);

        await LanPriceMigration.MigrateLanAsync(database);

        foreach (var (code, _, after) in LanPriceMigration.Changes.Where(change => change.Code is not ("COAX-RUN" or "CAMERA-INSTALL")))
        {
            Assert.Equal(after, (await LanPriceMigration.ReadAsync(database, "lan", code)).Price);
        }

        Assert.Equal(99m, (await LanPriceMigration.ReadAsync(database, "lan", "COAX-RUN")).Price);
        Assert.Equal(0, await Rows.ScalarAsync<long>(database, "SELECT count(*) FROM lan.catalog_items WHERE code = 'CAMERA-INSTALL'"));
    }
}
