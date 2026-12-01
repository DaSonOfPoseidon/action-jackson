using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class InvoicesPerQuote : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_quote_id",
                schema: "lan",
                table: "invoices");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_quote_id",
                schema: "lan",
                table: "invoices",
                column: "quote_id",
                unique: true,
                filter: "status <> 'Cancelled'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_invoices_discount",
                schema: "lan",
                table: "invoices",
                sql: "discount <= 100");

            migrationBuilder.AddCheckConstraint(
                name: "ck_invoices_notes",
                schema: "lan",
                table: "invoices",
                sql: "char_length(notes) <= 4000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_quote_id",
                schema: "lan",
                table: "invoices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_invoices_discount",
                schema: "lan",
                table: "invoices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_invoices_notes",
                schema: "lan",
                table: "invoices");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_quote_id",
                schema: "lan",
                table: "invoices",
                column: "quote_id",
                unique: true);
        }
    }
}
