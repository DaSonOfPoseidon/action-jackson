using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

// The car vehicle price list: its checks, its keys and what happens to its parts. The migration is the same in both business
// schemas (lan keeps the table empty and unused), so each fact is tried in both.
public class VehiclePriceTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private const string Unique = "23505";
    private const string Check = "23514";
    private const string Restrict = "23001";

    public static TheoryData<string> Schemas => new() { "lan", "car" };

    private BusinessDbContext Open(string schema) => schema == "lan" ? database.Lan() : database.Car();

    private static CatalogItem Item() => new()
    {
        Code = $"P-{Guid.NewGuid():N}"[..20],
        Name = "A part",
        Description = "A part",
        Category = "Parts",
        UnitLabel = "each",
        Price = 10m,
    };

    private static VehiclePrice Price(int from = 2018, int to = 2022, string service = "car-audio") => new()
    {
        Make = "Honda",
        Model = "Civic",
        MakeKey = "honda",
        ModelKey = "civic",
        YearFrom = from,
        YearTo = to,
        Service = service,
        LaborHours = 1.5m,
    };

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task The_tables_the_checks_and_the_match_index_exist(string schema)
    {
        foreach (var table in new[] { "vehicle_prices", "vehicle_price_parts" })
        {
            Assert.Equal(1, await Rows.ScalarAsync<long>(database, $"SELECT count(*) FROM information_schema.tables WHERE table_schema = '{schema}' AND table_name = '{table}'"));
        }

        foreach (var constraint in new[]
        {
            "ck_vehicle_prices_years", "ck_vehicle_prices_labor_hours", "ck_vehicle_prices_keys", "ck_vehicle_price_parts_quantity",
            "ck_vehicle_prices_install_minutes_adjust",
        })
        {
            Assert.Equal(1, await Rows.ScalarAsync<long>(database, $"SELECT count(*) FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = '{schema}' AND c.conname = '{constraint}'"));
        }

        Assert.Equal(1, await Rows.ScalarAsync<long>(database, $"SELECT count(*) FROM pg_indexes WHERE schemaname = '{schema}' AND indexname = 'ix_vehicle_prices_match'"));
        var definition = await Rows.ScalarAsync<string>(database, $"SELECT indexdef FROM pg_indexes WHERE schemaname = '{schema}' AND indexname = 'ix_vehicle_prices_match'");
        Assert.Contains("(make_key, model_key, service)", definition, StringComparison.Ordinal);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task A_price_whose_years_run_backwards_is_refused(string schema)
    {
        await using var db = Open(schema);
        db.VehiclePrices.Add(Price(from: 2022, to: 2018));

        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal(Check, failure?.SqlState);
        Assert.Equal("ck_vehicle_prices_years", failure?.ConstraintName);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task One_year_and_the_widest_range_are_stored(string schema)
    {
        await using var db = Open(schema);
        db.VehiclePrices.AddRange(Price(2020, 2020), Price(1950, 2100, "security"));

        Assert.Null(await Rows.SaveFailureAsync(db));
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task An_entry_has_no_adjustment_until_one_is_set_and_the_edges_are_stored(string schema)
    {
        await using var db = Open(schema);
        var plain = Price();
        db.VehiclePrices.AddRange(plain, Adjusted(-240, "security"), Adjusted(240, "lighting"), Adjusted(15, "remote-start"));

        Assert.Null(await Rows.SaveFailureAsync(db));
        Assert.Equal(0, plain.InstallMinutesAdjust);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task An_adjustment_off_the_steps_or_out_of_range_is_refused(string schema)
    {
        foreach (var minutes in new[] { 7, -7, 241, -241, 255, 1000 })
        {
            await using var db = Open(schema);
            db.VehiclePrices.Add(Adjusted(minutes, "car-audio"));
            Assert.Equal("ck_vehicle_prices_install_minutes_adjust", (await Rows.SaveFailureAsync(db))?.ConstraintName);
        }
    }

    private static VehiclePrice Adjusted(int minutes, string service)
    {
        var price = Price(service: service);
        price.InstallMinutesAdjust = minutes;
        return price;
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task Negative_labor_hours_and_an_empty_key_are_refused(string schema)
    {
        await using var negative = Open(schema);
        var bad = Price();
        bad.LaborHours = -0.01m;
        negative.VehiclePrices.Add(bad);
        Assert.Equal("ck_vehicle_prices_labor_hours", (await Rows.SaveFailureAsync(negative))?.ConstraintName);

        await using var noMake = Open(schema);
        var emptyMake = Price();
        emptyMake.MakeKey = "";
        noMake.VehiclePrices.Add(emptyMake);
        Assert.Equal("ck_vehicle_prices_keys", (await Rows.SaveFailureAsync(noMake))?.ConstraintName);

        await using var noModel = Open(schema);
        var emptyModel = Price();
        emptyModel.ModelKey = "";
        noModel.VehiclePrices.Add(emptyModel);
        Assert.Equal("ck_vehicle_prices_keys", (await Rows.SaveFailureAsync(noModel))?.ConstraintName);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task A_part_has_a_positive_quantity_and_is_listed_once_per_price(string schema)
    {
        await using var db = Open(schema);
        var item = Item();
        var price = Price();
        db.CatalogItems.Add(item);
        db.VehiclePrices.Add(price);
        await db.SaveChangesAsync();

        db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = 0m });
        Assert.Equal("ck_vehicle_price_parts_quantity", (await Rows.SaveFailureAsync(db))?.ConstraintName);
        db.ChangeTracker.Clear();

        db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = 2m });
        Assert.Null(await Rows.SaveFailureAsync(db));

        await using var again = Open(schema);
        again.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = 1m });
        Assert.Equal(Unique, (await Rows.SaveFailureAsync(again))?.SqlState);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task Deleting_a_price_takes_its_parts_with_it_and_leaves_the_catalog_item(string schema)
    {
        await using var db = Open(schema);
        var item = Item();
        var price = Price();
        db.CatalogItems.Add(item);
        db.VehiclePrices.Add(price);
        await db.SaveChangesAsync();
        db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = 1m });
        await db.SaveChangesAsync();

        await db.VehiclePrices.Where(row => row.Id == price.Id).ExecuteDeleteAsync();

        Assert.Equal(0, await db.VehiclePriceParts.CountAsync(part => part.VehiclePriceId == price.Id));
        Assert.Equal(1, await db.CatalogItems.CountAsync(row => row.Id == item.Id));
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task A_catalog_item_that_a_price_uses_cannot_be_deleted_and_the_refusal_is_a_restrict_violation(string schema)
    {
        await using var db = Open(schema);
        var item = Item();
        var price = Price();
        db.CatalogItems.Add(item);
        db.VehiclePrices.Add(price);
        await db.SaveChangesAsync();
        db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = item.Id, Quantity = 1m });
        await db.SaveChangesAsync();

        var failure = await Rows.ExecuteFailureAsync(database, $"DELETE FROM {schema}.catalog_items WHERE id = '{item.Id}'");

        // ON DELETE RESTRICT is a restrict violation (23001), not a foreign key violation (23503): the handlers that map it know both.
        Assert.Equal(Restrict, failure?.SqlState);
    }

    [DbTheory]
    [MemberData(nameof(Schemas))]
    public async Task A_part_of_a_missing_item_or_price_is_refused(string schema)
    {
        await using var db = Open(schema);
        var price = Price();
        db.VehiclePrices.Add(price);
        await db.SaveChangesAsync();

        db.VehiclePriceParts.Add(new VehiclePricePart { VehiclePriceId = price.Id, CatalogItemId = Guid.NewGuid(), Quantity = 1m });
        Assert.Equal("23503", (await Rows.SaveFailureAsync(db))?.SqlState);
    }

    [DbFact]
    public async Task Each_site_keeps_its_own_prices()
    {
        await using var lan = database.Lan();
        await using var car = database.Car();
        var price = Price();
        car.VehiclePrices.Add(price);
        await car.SaveChangesAsync();

        Assert.Equal(1, await car.VehiclePrices.CountAsync(row => row.Id == price.Id));
        Assert.Equal(0, await lan.VehiclePrices.CountAsync(row => row.Id == price.Id));
    }
}
