using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class MatchLanCatalogPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The seeder only inserts, so a database made before the lan service pages' prices were seeded keeps the old ones.
            // A price an admin already changed (not the old seeded one) stays, and updated_at moves so an admin who has the
            // item open gets the catalog's 409 instead of saving the old price back. No schema change.
            foreach (var (code, before, after) in Prices)
            {
                migrationBuilder.Sql(Reprice(code, before, after));
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (code, before, after) in Prices)
            {
                migrationBuilder.Sql(Reprice(code, after, before));
            }
        }

        // code, the price the seed used to have, the price the lan service pages advertise
        private static readonly (string Code, string Before, string After)[] Prices =
        [
            ("CAT6-RUN", "100.00", "150.00"),
            ("CAT6A-RUN", "150.00", "200.00"),
            ("COAX-RUN", "150.00", "125.00"),
            ("FIBER-RUN", "150.00", "300.00"),
            ("CAMERA-INSTALL", "50.00", "150.00"),
        ];

        private static string Reprice(string code, string from, string to) =>
            $"UPDATE lan.catalog_items SET price = {to}, updated_at = now() WHERE code = '{code}' AND price = {from}";
    }
}
