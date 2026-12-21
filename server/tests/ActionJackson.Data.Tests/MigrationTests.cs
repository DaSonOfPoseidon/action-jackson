using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

public class MigrationTests(EmptyTestDatabase database) : IClassFixture<EmptyTestDatabase>
{
    private static readonly string[] Schemas = ["core", "lan", "car", "main", "dev"];

    [DbFact]
    public async Task Migrating_an_empty_database_creates_the_five_schemas()
    {
        await database.MigrateAndSeedAsync();

        await using var connection = await database.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT schema_name FROM information_schema.schemata WHERE schema_name = ANY(@names) ORDER BY 1";
        command.Parameters.AddWithValue("names", Schemas);
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            found.Add(reader.GetString(0));
        }

        Assert.Equal(Schemas.Order(), found);
    }

    [DbFact]
    public async Task Each_schema_keeps_its_own_history_table()
    {
        await database.MigrateAndSeedAsync();

        foreach (var schema in Schemas)
        {
            var rows = await Rows.ScalarAsync<long>(database, $"SELECT count(*) FROM {schema}.__ef_migrations");
            // core has had a second and a third migration, and the two business schemas a second, a third, a fourth (the vehicle prices) a fifth (the install time adjustment) and a sixth (the offline refusals), and lan a seventh (the catalog prices, a data fix car has no rows for), and both an eighth (the cost of a purchased equipment line, which lan has as its eighth and car as its seventh),
            // since the schemas were first made.
            Assert.Equal(schema is "lan" ? 8 : schema is "car" ? 7 : schema is "core" ? 3 : 1, rows);
        }
    }

    [DbFact]
    public async Task The_retention_indexes_exist()
    {
        await database.MigrateAndSeedAsync();

        foreach (var index in new[]
        {
            "ix_page_views_site_at", "ix_web_vitals_site_at", "ix_request_metrics_at", "ix_client_errors_last_seen",
            "ix_server_errors_last_seen", "ix_email_outbox_status_sent_at", "ix_edge_receipts_created_at",
        })
        {
            Assert.Equal(1, await Rows.ScalarAsync<long>(database, $"SELECT count(*) FROM pg_indexes WHERE schemaname = 'core' AND indexname = '{index}'"));
        }
    }

    [DbFact]
    public async Task Migrating_again_is_a_no_op()
    {
        await database.MigrateAndSeedAsync();
        var before = await Rows.ScalarAsync<long>(
            database,
            "SELECT (SELECT count(*) FROM core.__ef_migrations) + (SELECT count(*) FROM lan.__ef_migrations)");

        await database.MigrateAndSeedAsync();

        var after = await Rows.ScalarAsync<long>(
            database,
            "SELECT (SELECT count(*) FROM core.__ef_migrations) + (SELECT count(*) FROM lan.__ef_migrations)");
        Assert.Equal(before, after);
    }

    [DbFact]
    public async Task The_model_matches_the_migrations_for_every_context()
    {
        await database.MigrateAndSeedAsync();

        await using var core = database.Core();
        await using var lan = database.Lan();
        await using var car = database.Car();
        await using var main = database.Main();
        await using var dev = database.Dev();

        foreach (var db in new DbContext[] { core, lan, car, main, dev })
        {
            Assert.False(db.Database.HasPendingModelChanges(), db.GetType().Name + " has model changes with no migration");
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
    }
}
