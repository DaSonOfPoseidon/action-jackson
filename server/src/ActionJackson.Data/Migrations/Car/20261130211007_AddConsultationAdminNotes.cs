using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Car
{
    /// <inheritdoc />
    public partial class AddConsultationAdminNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "admin_notes",
                schema: "car",
                table: "consultation_requests",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_consultation_requests_admin_notes",
                schema: "car",
                table: "consultation_requests",
                sql: "char_length(admin_notes) <= 4000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_consultation_requests_admin_notes",
                schema: "car",
                table: "consultation_requests");

            migrationBuilder.DropColumn(
                name: "admin_notes",
                schema: "car",
                table: "consultation_requests");
        }
    }
}
