using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class RedesignOtpAndAddPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "OTP",
                table: "Trips",
                newName: "OtpHash");

            migrationBuilder.AddColumn<DateTime>(
                name: "OtpExpiresAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Payment_ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Trip_ID = table.Column<int>(type: "int", nullable: false),
                    AmountCharged = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    OriginalFare = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TransactionReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Payment_ID);
                    table.ForeignKey(
                        name: "FK_Payments_Trips_Trip_ID",
                        column: x => x.Trip_ID,
                        principalTable: "Trips",
                        principalColumn: "Trip_ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_Trip_ID",
                table: "Payments",
                column: "Trip_ID",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropColumn(
                name: "OtpExpiresAt",
                table: "Trips");

            migrationBuilder.RenameColumn(
                name: "OtpHash",
                table: "Trips",
                newName: "OTP");
        }
    }
}
