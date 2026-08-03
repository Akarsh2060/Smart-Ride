using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartRide.Migrations
{
    /// <inheritdoc />
    public partial class AddTripTrackingFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ── Drivers.ProfilePicture ────────────────────────────────────────────
            // This column was added to the database directly by the Program.cs
            // startup guard before any migration recorded it.  Use an idempotent
            // guard so the migration is safe whether or not the column already exists.
            migrationBuilder.Sql(@"
                IF COL_LENGTH('Drivers', 'ProfilePicture') IS NULL
                BEGIN
                    ALTER TABLE [Drivers]
                    ADD [ProfilePicture] nvarchar(260) NULL;
                END
            ");

            // ── Trips — granular ride-tracking fields ─────────────────────────────

            // Granular trip phase (int; 0 = Pending)
            migrationBuilder.AddColumn<int>(
                name: "Phase",
                table: "Trips",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Persisted driver GPS location
            migrationBuilder.AddColumn<double>(
                name: "DriverCurrentLat",
                table: "Trips",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DriverCurrentLng",
                table: "Trips",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            // Route progress ratio (0.0 – 1.0)
            migrationBuilder.AddColumn<double>(
                name: "RouteProgressRatio",
                table: "Trips",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            // Phase timestamps (all UTC, all nullable)
            migrationBuilder.AddColumn<DateTime>(
                name: "AcceptedAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArrivedAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartedAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAt",
                table: "Trips",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Phase",              table: "Trips");
            migrationBuilder.DropColumn(name: "DriverCurrentLat",   table: "Trips");
            migrationBuilder.DropColumn(name: "DriverCurrentLng",   table: "Trips");
            migrationBuilder.DropColumn(name: "RouteProgressRatio", table: "Trips");
            migrationBuilder.DropColumn(name: "AcceptedAt",         table: "Trips");
            migrationBuilder.DropColumn(name: "ArrivedAt",          table: "Trips");
            migrationBuilder.DropColumn(name: "StartedAt",          table: "Trips");
            migrationBuilder.DropColumn(name: "CompletedAt",        table: "Trips");

            migrationBuilder.DropColumn(
                name: "ProfilePicture",
                table: "Drivers");
        }
    }
}
