using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class UpdateAdminPasswordHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM sys.columns c
                           JOIN sys.types t ON c.user_type_id = t.user_type_id
                           WHERE OBJECT_NAME(c.object_id) = 'Trips'
                             AND c.name = 'Status'
                             AND t.name = 'nvarchar' AND c.max_length = -1)
                BEGIN
                    DECLARE @var nvarchar(max);
                    SELECT @var = QUOTENAME([d].[name])
                    FROM [sys].[default_constraints] [d]
                    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
                    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Trips]') AND [c].[name] = N'Status');
                    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Trips] DROP CONSTRAINT ' + @var + ';');
                    ALTER TABLE [Trips] ALTER COLUMN [Status] nvarchar(450) NOT NULL;
                END
            ");

            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM sys.columns c
                           JOIN sys.types t ON c.user_type_id = t.user_type_id
                           WHERE OBJECT_NAME(c.object_id) = 'Trips'
                             AND c.name = 'SharedRideGroupId'
                             AND t.name = 'nvarchar' AND c.max_length = -1)
                BEGIN
                    DECLARE @var1 nvarchar(max);
                    SELECT @var1 = QUOTENAME([d].[name])
                    FROM [sys].[default_constraints] [d]
                    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
                    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Trips]') AND [c].[name] = N'SharedRideGroupId');
                    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [Trips] DROP CONSTRAINT ' + @var1 + ';');
                    ALTER TABLE [Trips] ALTER COLUMN [SharedRideGroupId] nvarchar(450) NULL;
                END
            ");

            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "$2a$11$WewEaG6REjhs0ANIsZdB0uLCdiy0kvs03tpiOtF0HE3ya8tU18Qx.");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_BookingDate' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_BookingDate] ON [Trips] ([BookingDate]);
            ");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Driver_ID' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Driver_ID] ON [Trips] ([Driver_ID]);
            ");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Driver_ID_Status' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Driver_ID_Status] ON [Trips] ([Driver_ID], [Status]);
            ");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_SharedRideGroupId' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_SharedRideGroupId] ON [Trips] ([SharedRideGroupId]);
            ");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Status' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Status] ON [Trips] ([Status]);
            ");

            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_User_ID' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_User_ID] ON [Trips] ([User_ID]);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Trips_BookingDate",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_Driver_ID",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_Driver_ID_Status",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_SharedRideGroupId",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_Status",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_User_ID",
                table: "Trips");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Trips",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.AlterColumn<string>(
                name: "SharedRideGroupId",
                table: "Trips",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)",
                oldNullable: true);

            migrationBuilder.UpdateData(
                table: "Users",
                keyColumn: "User_ID",
                keyValue: 1,
                column: "Password",
                value: "admin");
        }
    }
}
