using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class AddVehiclePrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vehicle_prices",
                schema: "lan",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    make = table.Column<string>(type: "text", nullable: false),
                    model = table.Column<string>(type: "text", nullable: false),
                    make_key = table.Column<string>(type: "text", nullable: false),
                    model_key = table.Column<string>(type: "text", nullable: false),
                    year_from = table.Column<int>(type: "integer", nullable: false),
                    year_to = table.Column<int>(type: "integer", nullable: false),
                    service = table.Column<string>(type: "text", nullable: false),
                    labor_hours = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vehicle_prices", x => x.id);
                    table.CheckConstraint("ck_vehicle_prices_keys", "make_key <> '' AND model_key <> ''");
                    table.CheckConstraint("ck_vehicle_prices_labor_hours", "labor_hours >= 0");
                    table.CheckConstraint("ck_vehicle_prices_years", "year_from <= year_to");
                });

            migrationBuilder.CreateTable(
                name: "vehicle_price_parts",
                schema: "lan",
                columns: table => new
                {
                    vehicle_price_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vehicle_price_parts", x => new { x.vehicle_price_id, x.catalog_item_id });
                    table.CheckConstraint("ck_vehicle_price_parts_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_vehicle_price_parts_catalog_items_catalog_item_id",
                        column: x => x.catalog_item_id,
                        principalSchema: "lan",
                        principalTable: "catalog_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vehicle_price_parts_vehicle_prices_vehicle_price_id",
                        column: x => x.vehicle_price_id,
                        principalSchema: "lan",
                        principalTable: "vehicle_prices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_price_parts_catalog_item_id",
                schema: "lan",
                table: "vehicle_price_parts",
                column: "catalog_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_prices_match",
                schema: "lan",
                table: "vehicle_prices",
                columns: new[] { "make_key", "model_key", "service" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vehicle_price_parts",
                schema: "lan");

            migrationBuilder.DropTable(
                name: "vehicle_prices",
                schema: "lan");
        }
    }
}
