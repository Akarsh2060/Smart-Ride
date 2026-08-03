using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class Phase1BugFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ── Ensure Status column is indexable (nvarchar(max) cannot be indexed) ──
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Trips', 'Status') IS NULL OR
                   EXISTS (SELECT 1 FROM sys.columns c
                           JOIN sys.types t ON c.user_type_id = t.user_type_id
                           WHERE OBJECT_NAME(c.object_id) = 'Trips'
                             AND c.name = 'Status'
                             AND (t.name = 'nvarchar' AND c.max_length = -1))
                BEGIN
                    ALTER TABLE [Trips] ALTER COLUMN [Status] nvarchar(450) NOT NULL;
                END
            ");

            // ── Ensure SharedRideGroupId column is indexable ──────────────────
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT 1 FROM sys.columns c
                           JOIN sys.types t ON c.user_type_id = t.user_type_id
                           WHERE OBJECT_NAME(c.object_id) = 'Trips'
                             AND c.name = 'SharedRideGroupId'
                             AND (t.name = 'nvarchar' AND c.max_length = -1))
                BEGIN
                    ALTER TABLE [Trips] ALTER COLUMN [SharedRideGroupId] nvarchar(450) NULL;
                END
            ");

            // ── Trip table indexes (missing from all prior migrations) ──────────
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Status' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Status] ON [Trips] ([Status]);
            ");
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_User_ID' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_User_ID] ON [Trips] ([User_ID]);
            ");
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Driver_ID' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Driver_ID] ON [Trips] ([Driver_ID]);
            ");
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_SharedRideGroupId' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_SharedRideGroupId] ON [Trips] ([SharedRideGroupId]);
            ");
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_Driver_ID_Status' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_Driver_ID_Status] ON [Trips] ([Driver_ID], [Status]);
            ");
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Trips_BookingDate' AND object_id = OBJECT_ID('Trips'))
                    CREATE INDEX [IX_Trips_BookingDate] ON [Trips] ([BookingDate]);
            ");

            // ── Replace plain-text seeded admin password with bcrypt hash ───────
            // Password remains "admin" — now stored as a bcrypt hash instead of plain text
            migrationBuilder.Sql(@"
                UPDATE [Users]
                SET [Password] = '$2a$11$xRa17StFIPjadR0Fn9ir6exsk0BMqXL/qnrXPBknHqQEp7JjXeN4S'
                WHERE [User_ID] = 1 AND [Password] = 'admin';
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_Status] ON [Trips];");
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_User_ID] ON [Trips];");
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_Driver_ID] ON [Trips];");
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_SharedRideGroupId] ON [Trips];");
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_Driver_ID_Status] ON [Trips];");
            migrationBuilder.Sql("DROP INDEX IF EXISTS [IX_Trips_BookingDate] ON [Trips];");
        }
    }
}
