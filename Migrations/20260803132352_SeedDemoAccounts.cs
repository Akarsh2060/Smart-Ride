using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class SeedDemoAccounts : Migration
    {
        // BCrypt hashes generated with workFactor:12
        // Admin@123  → $2a$12$Hay6ekJAE9KNQcJMrUEFseWErfPQ8/nZ78WgHTX.5HoT7d6hm.NYC
        // Driver@123 → $2a$12$BdT1HzMAoBpxL43Qw5caje4cLWYW8dS8pbDODEcLc8Q1t8h.VbXAO
        // User@123   → $2a$12$Wl1NoshFKQj28aGZcv66Ku9uNTRU.tvtj.pw2cihvOq11XcbF6roy

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ── 1. Reset admin password to Admin@123 (bcrypt wf12) ────────────
            migrationBuilder.Sql(@"
                UPDATE [Users]
                SET [Password] = '$2a$12$Hay6ekJAE9KNQcJMrUEFseWErfPQ8/nZ78WgHTX.5HoT7d6hm.NYC'
                WHERE [User_ID] = 1 AND [Email] = 'admin@smartride.com';
            ");

            // ── 2. Seed demo passenger (User@123) ─────────────────────────────
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM [Users] WHERE [Email] = 'user@smartride.com')
                BEGIN
                    INSERT INTO [Users]
                        ([Name], [Email], [Phone], [Role], [Password], [Address], [ProfilePicture])
                    VALUES
                        ('Demo Passenger', 'user@smartride.com', '9000000001', 'Passenger',
                         '$2a$12$Wl1NoshFKQj28aGZcv66Ku9uNTRU.tvtj.pw2cihvOq11XcbF6roy',
                         'SmartRide Demo', 'default.jpg');
                END
            ");

            // ── 3. Seed demo driver (Driver@123) ──────────────────────────────
            // Requires a valid CabTypeId — use CabType Id=1 (Mini), seeded in SeedAdminAndCabs
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM [Drivers] WHERE [Email] = 'driver@smartride.com')
                BEGIN
                    DECLARE @cabId INT = (SELECT TOP 1 [Id] FROM [CabTypes] WHERE [Status] = 'Active' ORDER BY [Id]);
                    IF @cabId IS NOT NULL
                    BEGIN
                        INSERT INTO [Drivers]
                            ([Name], [Email], [Phone], [Password], [VehicleNo], [CarModel],
                             [VehicleModel], [CabTypeId], [IsVerified], [AccountStatus],
                             [IsAvailable], [IsActive], [LicenseFileName], [ProfilePicture],
                             [UpiId], [QrCodePath], [Experience])
                        VALUES
                            ('Demo Driver', 'driver@smartride.com', '9000000002',
                             '$2a$12$BdT1HzMAoBpxL43Qw5caje4cLWYW8dS8pbDODEcLc8Q1t8h.VbXAO',
                             'DL01AB1234', 'Swift Dzire', 'Swift Dzire',
                             @cabId, 'Approved', 'Active',
                             1, 1, '', 'default.jpg', '', '', 2);
                    END
                END
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DELETE FROM [Users] WHERE [Email] = 'user@smartride.com';");
            migrationBuilder.Sql(@"DELETE FROM [Drivers] WHERE [Email] = 'driver@smartride.com';");
        }
    }
}
