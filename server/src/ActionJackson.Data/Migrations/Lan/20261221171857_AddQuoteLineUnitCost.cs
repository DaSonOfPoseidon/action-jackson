using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class AddQuoteLineUnitCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "unit_cost",
                schema: "lan",
                table: "quote_lines",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_quote_lines_unit_cost",
                schema: "lan",
                table: "quote_lines",
                sql: "unit_cost IS NULL OR (unit_cost > 0 AND NOT is_labor AND catalog_item_id IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_quote_lines_unit_cost",
                schema: "lan",
                table: "quote_lines");

            migrationBuilder.DropColumn(
                name: "unit_cost",
                schema: "lan",
                table: "quote_lines");
        }
    }
}
