using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class SyncAdminPasswordSeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "$2a$12$Hay6ekJAE9KNQcJMrUEFseWErfPQ8/nZ78WgHTX.5HoT7d6hm.NYC");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "$2a$11$xRa17StFIPjadR0Fn9ir6exsk0BMqXL/qnrXPBknHqQEp7JjXeN4S");
        }
    }
}
