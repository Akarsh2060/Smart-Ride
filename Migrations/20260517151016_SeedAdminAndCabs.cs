using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class SeedAdminAndCabs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "CabTypes",
                columns: new[] { "Id", "BaseFare", "Capacity", "Name", "PerKmFare", "Status" },
                values: new object[,]
                {
                    { 1, 50m, 4, "Mini", 10m, "Active" },
                    { 2, 80m, 4, "Sedan", 15m, "Active" },
                    { 3, 120m, 6, "SUV", 20m, "Active" }
                });

            migrationBuilder.InsertData(
                table: "Users",
                columns: new[] { "User_ID", "Address", "Email", "Name", "Password", "Phone", "ProfilePicture", "Role" },
                values: new object[] { 1, "SmartRide HQ", "admin@smartride.com", "System Admin", "admin", "1234567890", "", "Admin" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "CabTypes",
                keyColumn: "Id",
                keyValue: 1);

            migrationBuilder.DeleteData(
                table: "CabTypes",
                keyColumn: "Id",
                keyValue: 2);

            migrationBuilder.DeleteData(
                table: "CabTypes",
                keyColumn: "Id",
                keyValue: 3);

            migrationBuilder.DeleteData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1);
        }
    }
}
