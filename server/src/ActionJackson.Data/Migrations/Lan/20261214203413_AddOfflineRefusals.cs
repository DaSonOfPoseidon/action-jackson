using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class AddOfflineRefusals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "offline_refusals",
                schema: "lan",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    refused_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    detail = table.Column<string>(type: "text", nullable: true),
                    errors = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    name = table.Column<string>(type: "text", nullable: true),
                    email = table.Column<string>(type: "text", nullable: true),
                    phone = table.Column<string>(type: "text", nullable: true),
                    body = table.Column<string>(type: "jsonb", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offline_refusals", x => x.id);
                    table.CheckConstraint("ck_offline_refusals_errors", "jsonb_typeof(\"errors\") = 'object'");
                    table.CheckConstraint("ck_offline_refusals_kind", "kind IN ('consultation', 'booking')");
                    table.CheckConstraint("ck_offline_refusals_status", "status BETWEEN 400 AND 499");
                });

            migrationBuilder.CreateIndex(
                name: "ix_offline_refusals_idempotency_key",
                schema: "lan",
                table: "offline_refusals",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_offline_refusals_received_at",
                schema: "lan",
                table: "offline_refusals",
                column: "received_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "offline_refusals",
                schema: "lan");
        }
    }
}
