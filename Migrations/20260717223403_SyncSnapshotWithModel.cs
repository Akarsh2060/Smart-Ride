using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class SyncSnapshotWithModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Users', 'DemoLat') IS NULL
                    ALTER TABLE [Users] ADD [DemoLat] float NULL;
            ");
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Users', 'DemoLng') IS NULL
                    ALTER TABLE [Users] ADD [DemoLng] float NULL;
            ");
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Drivers', 'DemoLat') IS NULL
                    ALTER TABLE [Drivers] ADD [DemoLat] float NULL;
            ");
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Drivers', 'DemoLng') IS NULL
                    ALTER TABLE [Drivers] ADD [DemoLng] float NULL;
            ");

            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "$2a$11$xRa17StFIPjadR0Fn9ir6exsk0BMqXL/qnrXPBknHqQEp7JjXeN4S");

            migrationBuilder.Sql(@"
                IF OBJECT_ID(N'SharedRidePassengers', N'U') IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SharedRidePassengers_SharedRideGroupId_SlotStatus' AND object_id = OBJECT_ID('SharedRidePassengers'))
                    CREATE INDEX [IX_SharedRidePassengers_SharedRideGroupId_SlotStatus] ON [SharedRidePassengers] ([SharedRideGroupId], [SlotStatus]);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SharedRidePassengers_SharedRideGroupId_SlotStatus",
                table: "SharedRidePassengers");

            migrationBuilder.DropColumn(
                name: "DemoLat",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "DemoLng",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "DemoLat",
                table: "Drivers");

            migrationBuilder.DropColumn(
                name: "DemoLng",
                table: "Drivers");

            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "$2a$11$WewEaG6REjhs0ANIsZdB0uLCdiy0kvs03tpiOtF0HE3ya8tU18Qx.");
        }
    }
}
