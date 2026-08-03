using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddDriverUpiAndQr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "QrCodePath",
                table: "Drivers",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpiId",
                table: "Drivers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "QrCodePath",
                table: "Drivers");

            migrationBuilder.DropColumn(
                name: "UpiId",
                table: "Drivers");
        }
    }
}
