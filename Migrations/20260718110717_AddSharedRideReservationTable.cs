using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddSharedRideReservationTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SharedRideReservations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReservationKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    AnchorTripId = table.Column<int>(type: "int", nullable: false),
                    CandidateTripId = table.Column<int>(type: "int", nullable: false),
                    CandidateUserId = table.Column<int>(type: "int", nullable: false),
                    DriverId = table.Column<int>(type: "int", nullable: false),
                    GroupId = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DriverAcceptedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PassengerConfirmedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DetourKm = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    EtaMinutes = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    SoloFare = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    SharedFare = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    ProjectedSavings = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    Score = table.Column<double>(type: "float", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedRideReservations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_AnchorTripId",
                table: "SharedRideReservations",
                column: "AnchorTripId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_CandidateTripId",
                table: "SharedRideReservations",
                column: "CandidateTripId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_DriverId",
                table: "SharedRideReservations",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_ExpiresAt",
                table: "SharedRideReservations",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_ReservationKey",
                table: "SharedRideReservations",
                column: "ReservationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedRideReservations_Status",
                table: "SharedRideReservations",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SharedRideReservations");
        }
    }
}
