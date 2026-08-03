using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminAccountFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PasswordResetTokens",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Token = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: true),
                    DriverId = table.Column<int>(type: "int", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsUsed = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetTokens", x => x.Id);
                    table.CheckConstraint("CK_PasswordResetToken_OneAccount", "([UserId] IS NOT NULL AND [DriverId] IS NULL) OR ([UserId] IS NULL AND [DriverId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_PasswordResetTokens_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "DriverId");
                    table.ForeignKey(
                        name: "FK_PasswordResetTokens_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "User_ID");
                });

            migrationBuilder.CreateTable(
                name: "SosEvents",
                columns: table => new
                {
                    SosEvent_ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Trip_ID = table.Column<int>(type: "int", nullable: false),
                    TriggerType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ActivationTimestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DriverLatitude = table.Column<double>(type: "float", nullable: false),
                    DriverLongitude = table.Column<double>(type: "float", nullable: false),
                    ResolutionStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ResolutionTimestamp = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SosEvents", x => x.SosEvent_ID);
                });

            migrationBuilder.CreateTable(
                name: "TripRatings",
                columns: table => new
                {
                    Rating_ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Trip_ID = table.Column<int>(type: "int", nullable: false),
                    Passenger_ID = table.Column<int>(type: "int", nullable: false),
                    Driver_ID = table.Column<int>(type: "int", nullable: false),
                    Stars = table.Column<int>(type: "int", nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripRatings", x => x.Rating_ID);
                    table.ForeignKey(
                        name: "FK_TripRatings_Trips_Trip_ID",
                        column: x => x.Trip_ID,
                        principalTable: "Trips",
                        principalColumn: "Trip_ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetTokens_DriverId",
                table: "PasswordResetTokens",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetTokens_Token",
                table: "PasswordResetTokens",
                column: "Token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetTokens_UserId",
                table: "PasswordResetTokens",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SosEvents_ActivationTimestamp",
                table: "SosEvents",
                column: "ActivationTimestamp");

            migrationBuilder.CreateIndex(
                name: "IX_TripRatings_CreatedAt",
                table: "TripRatings",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_TripRatings_Driver_ID",
                table: "TripRatings",
                column: "Driver_ID");

            migrationBuilder.CreateIndex(
                name: "IX_TripRatings_Trip_ID_Passenger_ID",
                table: "TripRatings",
                columns: new[] { "Trip_ID", "Passenger_ID" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PasswordResetTokens");

            migrationBuilder.DropTable(
                name: "SosEvents");

            migrationBuilder.DropTable(
                name: "TripRatings");
        }
    }
}
