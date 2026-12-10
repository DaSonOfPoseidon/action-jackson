using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ActionJackson.Data.Migrations.Lan
{
    /// <inheritdoc />
    public partial class AddInstallMinutesAdjust : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "install_minutes_adjust",
                schema: "lan",
                table: "vehicle_prices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_vehicle_prices_install_minutes_adjust",
                schema: "lan",
                table: "vehicle_prices",
                sql: "install_minutes_adjust BETWEEN -240 AND 240 AND install_minutes_adjust % 15 = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_vehicle_prices_install_minutes_adjust",
                schema: "lan",
                table: "vehicle_prices");

            migrationBuilder.DropColumn(
                name: "install_minutes_adjust",
                schema: "lan",
                table: "vehicle_prices");
        }
    }
}
