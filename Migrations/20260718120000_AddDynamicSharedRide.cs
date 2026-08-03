using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddDynamicSharedRide : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ── 1. SharedRideGroups table ─────────────────────────────────────
            migrationBuilder.CreateTable(
                name: "SharedRideGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GroupKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    CabType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    DriverId = table.Column<int>(type: "int", nullable: true),
                    GroupStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, defaultValue: "Open"),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LockedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TotalRouteKm = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    SharedDistanceKm = table.Column<decimal>(type: "decimal(10,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedRideGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedRideGroups_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "DriverId",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideGroups_GroupKey",
                table: "SharedRideGroups",
                column: "GroupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideGroups_GroupStatus",
                table: "SharedRideGroups",
                column: "GroupStatus");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideGroups_DriverId",
                table: "SharedRideGroups",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideGroups_CreatedAt",
                table: "SharedRideGroups",
                column: "CreatedAt");

            // ── 2. SharedRidePassengers table ─────────────────────────────────
            migrationBuilder.CreateTable(
                name: "SharedRidePassengers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SharedRideGroupId = table.Column<int>(type: "int", nullable: false),
                    TripId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    OriginalFare = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    CurrentFare = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    Savings = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    PrivateDistanceKm = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    SharedDistanceKm = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    SeatsBooked = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                    SlotStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, defaultValue: "Active"),
                    JoinedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PickupLat = table.Column<double>(type: "float", nullable: false),
                    PickupLng = table.Column<double>(type: "float", nullable: false),
                    DropLat = table.Column<double>(type: "float", nullable: false),
                    DropLng = table.Column<double>(type: "float", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedRidePassengers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedRidePassengers_SharedRideGroups_SharedRideGroupId",
                        column: x => x.SharedRideGroupId,
                        principalTable: "SharedRideGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    // NoAction avoids multiple cascade paths through Trips
                    table.ForeignKey(
                        name: "FK_SharedRidePassengers_Trips_TripId",
                        column: x => x.TripId,
                        principalTable: "Trips",
                        principalColumn: "Trip_ID");
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedRidePassengers_TripId",
                table: "SharedRidePassengers",
                column: "TripId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedRidePassengers_SharedRideGroupId",
                table: "SharedRidePassengers",
                column: "SharedRideGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRidePassengers_UserId",
                table: "SharedRidePassengers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRidePassengers_SlotStatus",
                table: "SharedRidePassengers",
                column: "SlotStatus");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRidePassengers_SharedRideGroupId_SlotStatus",
                table: "SharedRidePassengers",
                columns: new[] { "SharedRideGroupId", "SlotStatus" });

            // ── 3. New nullable columns on Trips ──────────────────────────────

            // FK column pointing to the passenger's accounting row
            migrationBuilder.AddColumn<int>(
                name: "SharedRidePassengerId",
                table: "Trips",
                type: "int",
                nullable: true);

            // Typed fare columns (supplement existing string TotalFare / OriginalFare)
            migrationBuilder.AddColumn<decimal>(
                name: "SoloFare",
                table: "Trips",
                type: "decimal(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SharedFare",
                table: "Trips",
                type: "decimal(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SharedDistanceKm",
                table: "Trips",
                type: "decimal(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PrivateDistanceKm",
                table: "Trips",
                type: "decimal(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RideLocked",
                table: "Trips",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SharedActivatedAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);

            // Index on SharedRidePassengerId for join look-ups
            migrationBuilder.CreateIndex(
                name: "IX_Trips_SharedRidePassengerId",
                table: "Trips",
                column: "SharedRidePassengerId",
                unique: true,
                filter: "[SharedRidePassengerId] IS NOT NULL");

            // FK from Trips.SharedRidePassengerId → SharedRidePassengers.Id
            // SetNull so deleting a SharedRidePassenger row doesn't cascade-delete the Trip
            migrationBuilder.AddForeignKey(
                name: "FK_Trips_SharedRidePassengers_SharedRidePassengerId",
                table: "Trips",
                column: "SharedRidePassengerId",
                principalTable: "SharedRidePassengers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Remove FK first, then index, then columns on Trips
            migrationBuilder.DropForeignKey(
                name: "FK_Trips_SharedRidePassengers_SharedRidePassengerId",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_SharedRidePassengerId",
                table: "Trips");

            migrationBuilder.DropColumn(name: "SharedRidePassengerId", table: "Trips");
            migrationBuilder.DropColumn(name: "SoloFare",              table: "Trips");
            migrationBuilder.DropColumn(name: "SharedFare",            table: "Trips");
            migrationBuilder.DropColumn(name: "SharedDistanceKm",      table: "Trips");
            migrationBuilder.DropColumn(name: "PrivateDistanceKm",     table: "Trips");
            migrationBuilder.DropColumn(name: "RideLocked",            table: "Trips");
            migrationBuilder.DropColumn(name: "SharedActivatedAt",     table: "Trips");

            // Drop child table before parent
            migrationBuilder.DropTable(name: "SharedRidePassengers");
            migrationBuilder.DropTable(name: "SharedRideGroups");
        }
    }
}
