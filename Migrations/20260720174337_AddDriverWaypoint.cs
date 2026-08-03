using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddDriverWaypoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DriverWaypoints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TripId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Latitude = table.Column<double>(type: "float", nullable: false),
                    Longitude = table.Column<double>(type: "float", nullable: false),
                    LocationName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    WaypointType = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsReached = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReachedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverWaypoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriverWaypoints_Trips_TripId",
                        column: x => x.TripId,
                        principalTable: "Trips",
                        principalColumn: "Trip_ID",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DriverWaypoints_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "User_ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DriverWaypoints_IsReached",
                table: "DriverWaypoints",
                column: "IsReached");

            migrationBuilder.CreateIndex(
                name: "IX_DriverWaypoints_TripId",
                table: "DriverWaypoints",
                column: "TripId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverWaypoints_TripId_IsReached",
                table: "DriverWaypoints",
                columns: new[] { "TripId", "IsReached" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverWaypoints_UserId",
                table: "DriverWaypoints",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Trips_Users_User_ID",
                table: "Trips",
                column: "User_ID",
                principalTable: "Users",
                principalColumn: "User_ID",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Trips_Users_User_ID",
                table: "Trips");

            migrationBuilder.DropTable(
                name: "DriverWaypoints");
        }
    }
}
