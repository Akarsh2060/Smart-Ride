using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <summary>
    /// The Drivers.ProfilePicture column was added to the database directly via the
    /// Program.cs startup guard (ExecuteSqlRaw) before this migration was registered in
    /// __EFMigrationsHistory.  The column therefore already exists on every environment
    /// that has run the application.
    ///
    /// Up() is converted to an idempotent IF-NOT-EXISTS guard so that:
    ///   • Environments where the column exists  → ALTER TABLE is skipped, migration row inserted ✓
    ///   • Fresh environments (e.g. CI, new dev)  → column is created normally              ✓
    ///
    /// Down() is left unchanged; it remains safe to roll back on a fresh database.
    /// </summary>
    public partial class AddDriverProfilePicture : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Idempotent guard: only add the column when it does not already exist.
            // This prevents the duplicate-column error on databases where the column
            // was created by the Program.cs startup script before this migration ran.
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Drivers', 'ProfilePicture') IS NULL
                BEGIN
                    ALTER TABLE [Drivers]
                    ADD [ProfilePicture] nvarchar(260) NULL;
                END
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProfilePicture",
                table: "Drivers");
        }
    }
}
