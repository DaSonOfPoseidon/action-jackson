using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Core
{
    /// <inheritdoc />
    public partial class AddTelemetryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_web_vitals_site_at",
                schema: "core",
                table: "web_vitals",
                columns: new[] { "site", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_server_errors_last_seen",
                schema: "core",
                table: "server_errors",
                column: "last_seen");

            migrationBuilder.CreateIndex(
                name: "ix_request_metrics_at",
                schema: "core",
                table: "request_metrics",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_page_views_site_at",
                schema: "core",
                table: "page_views",
                columns: new[] { "site", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_email_outbox_status_sent_at",
                schema: "core",
                table: "email_outbox",
                columns: new[] { "status", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ix_edge_receipts_created_at",
                schema: "core",
                table: "edge_receipts",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_client_errors_last_seen",
                schema: "core",
                table: "client_errors",
                column: "last_seen");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_web_vitals_site_at",
                schema: "core",
                table: "web_vitals");

            migrationBuilder.DropIndex(
                name: "ix_server_errors_last_seen",
                schema: "core",
                table: "server_errors");

            migrationBuilder.DropIndex(
                name: "ix_request_metrics_at",
                schema: "core",
                table: "request_metrics");

            migrationBuilder.DropIndex(
                name: "ix_page_views_site_at",
                schema: "core",
                table: "page_views");

            migrationBuilder.DropIndex(
                name: "ix_email_outbox_status_sent_at",
                schema: "core",
                table: "email_outbox");

            migrationBuilder.DropIndex(
                name: "ix_edge_receipts_created_at",
                schema: "core",
                table: "edge_receipts");

            migrationBuilder.DropIndex(
                name: "ix_client_errors_last_seen",
                schema: "core",
                table: "client_errors");
        }
    }
}
