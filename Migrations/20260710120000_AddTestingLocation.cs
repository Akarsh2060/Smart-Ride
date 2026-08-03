using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddTestingLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TestingLocations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId   = table.Column<int>(type: "int", nullable: true),
                    DriverId = table.Column<int>(type: "int", nullable: true),
                    PlaceName  = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false, defaultValue: ""),
                    Latitude   = table.Column<double>(type: "float", nullable: false),
                    Longitude  = table.Column<double>(type: "float", nullable: false),
                    UpdatedAt  = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestingLocations", x => x.Id);
                    table.CheckConstraint(
                        "CK_TestingLocation_OneAccount",
                        "([UserId] IS NOT NULL AND [DriverId] IS NULL) OR ([UserId] IS NULL AND [DriverId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_TestingLocations_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "User_ID");
                    table.ForeignKey(
                        name: "FK_TestingLocations_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "DriverId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_TestingLocations_UserId",
                table: "TestingLocations",
                column: "UserId",
                unique: true,
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TestingLocations_DriverId",
                table: "TestingLocations",
                column: "DriverId",
                unique: true,
                filter: "[DriverId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "TestingLocations");
        }
    }
}
