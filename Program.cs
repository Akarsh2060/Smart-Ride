using Microsoft.EntityFrameworkCore;
using SmartRide.Models;
using SmartRide.Services;
using SmartRide.Hubs;

// Load .env file into environment variables before building configuration
DotNetEnv.Env.Load();

var builder = WebApplication.CreateBuilder(args);

// 1. Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();

// Register FareCalculator service
builder.Services.AddScoped<FareCalculator>();

// Register BookingService (advanced shared-ride, AI fare, concurrency-safe booking logic)
builder.Services.AddScoped<IBookingService, BookingService>();

// Register AIFareService with HttpClient
builder.Services.AddHttpClient<AIFareService>();

// Register QrService
builder.Services.AddHttpClient();
builder.Services.AddScoped<QrService>();

// Register PaymentTokenService (Requirements: 8.1)
builder.Services.AddScoped<PaymentTokenService>();

// 2. Database Connection & DbContext Registration
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// 3. Session Management
// Three separate session cookies so Passenger, Driver, and Admin can be
// logged in simultaneously in different browser tabs.
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    // Default session cookie — kept for backward-compat middleware wiring
    options.Cookie.Name = ".SmartRide.Session";
});

// 4. HttpContextAccessor Registration 
builder.Services.AddHttpContextAccessor();

// 5. SMTP Configuration
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("Smtp"));

builder.Services.AddSingleton<IPasswordHashService, BCryptHashService>();
builder.Services.AddScoped<ISmtpService, SmtpService>();

// Register SmsService (Requirements: 5.4)
builder.Services.AddScoped<ISmsService, TwilioSmsService>();

// Register RouteDeviationService (Requirements: 2.1, 2.5)
builder.Services.AddScoped<IVehicleCatalogService, VehicleCatalogService>();
builder.Services.AddSingleton<IRouteDeviationService, RouteDeviationService>();
builder.Services.AddSingleton<DriverPresenceService>();

// Register SosActivationService (Requirements: 4.1, 4.2, 4.5, 5.1, 5.2, 5.3, 5.6, 6.1)
builder.Services.AddScoped<ISosActivationService, SosActivationService>();

// ── Dynamic Shared Ride ───────────────────────────────────────────────────────
// Bind options from appsettings.json "SharedRideMatching" section
builder.Services.Configure<SharedRideMatchingOptions>(
    builder.Configuration.GetSection(SharedRideMatchingOptions.SectionName));

// Validate weight sum at startup — fail fast rather than silently miscalculate fares
var matchingOpts = builder.Configuration
    .GetSection(SharedRideMatchingOptions.SectionName)
    .Get<SharedRideMatchingOptions>() ?? new SharedRideMatchingOptions();
if (!matchingOpts.WeightsAreValid())
    throw new InvalidOperationException(
        "SharedRideMatching score weights must sum to 1.0. Check appsettings.json.");

// Core matching service — Scoped (owns EF DbContext)
builder.Services.AddScoped<ISharedRideMatchingService, SharedRideMatchingService>();

// Reservation service & worker
builder.Services.AddScoped<ISharedRideReservationService, SharedRideReservationService>();
builder.Services.AddHostedService<SharedRideReservationWorker>();

// Route overlap geometry — Singleton (pure math, no state)
builder.Services.AddSingleton<IRouteOverlapService, RouteOverlapService>();

// Dynamic fare engine — Scoped (needs DbContext for CalculateFromTripsAsync)
builder.Services.AddScoped<IDynamicFareEngine, DynamicFareEngine>();

// Shared-ride SignalR publisher — Scoped (uses IHubContext)
builder.Services.AddScoped<ISharedRideRealtimeService, SharedRideRealtimeService>();

// Background workers — Singleton hosted services; each creates its own scope per tick
builder.Services.AddHostedService<SharedRideMatchingWorker>();
builder.Services.AddHostedService<RideLockWorker>();
builder.Services.AddHostedService<FareUpdateWorker>();

var app = builder.Build();

// Apply pending migrations, then run lightweight schema guards for columns
// that were added outside the migration pipeline.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    // Ensure the schema is up-to-date before any column guards run.
    db.Database.Migrate();

    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'SharedRideReservations', N'U') IS NULL
        BEGIN
            CREATE TABLE [SharedRideReservations] (
                [Id]                   INT            NOT NULL IDENTITY(1,1),
                [ReservationKey]       NVARCHAR(50)   NOT NULL,
                [AnchorTripId]         INT            NOT NULL,
                [CandidateTripId]      INT            NOT NULL,
                [CandidateUserId]      INT            NOT NULL,
                [DriverId]             INT            NOT NULL,
                [GroupId]              INT            NULL,
                [Status]               NVARCHAR(30)   NOT NULL,
                [CreatedAt]            DATETIME2      NOT NULL,
                [ExpiresAt]            DATETIME2      NOT NULL,
                [DriverAcceptedAt]     DATETIME2      NULL,
                [PassengerConfirmedAt] DATETIME2      NULL,
                [CompletedAt]          DATETIME2      NULL,
                [DetourKm]             DECIMAL(10,2)  NOT NULL,
                [EtaMinutes]           DECIMAL(10,2)  NOT NULL,
                [SoloFare]             DECIMAL(10,2)  NOT NULL,
                [SharedFare]           DECIMAL(10,2)  NOT NULL,
                [ProjectedSavings]     DECIMAL(10,2)  NOT NULL,
                [Score]                FLOAT          NOT NULL,
                CONSTRAINT [PK_SharedRideReservations] PRIMARY KEY ([Id])
            );
            CREATE UNIQUE INDEX [IX_SharedRideReservations_ReservationKey]
                ON [SharedRideReservations] ([ReservationKey]);
            CREATE INDEX [IX_SharedRideReservations_Status]
                ON [SharedRideReservations] ([Status]);
            CREATE INDEX [IX_SharedRideReservations_CandidateTripId]
                ON [SharedRideReservations] ([CandidateTripId]);
            CREATE INDEX [IX_SharedRideReservations_AnchorTripId]
                ON [SharedRideReservations] ([AnchorTripId]);
            CREATE INDEX [IX_SharedRideReservations_DriverId]
                ON [SharedRideReservations] ([DriverId]);
            CREATE INDEX [IX_SharedRideReservations_ExpiresAt]
                ON [SharedRideReservations] ([ExpiresAt]);
        END");

    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('Drivers', 'ProfilePicture') IS NULL
            ALTER TABLE Drivers ADD ProfilePicture nvarchar(260) NULL");

    // ── DemoLat / DemoLng — in C# models but never migrated to the DB ────────
    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('Users', 'DemoLat') IS NULL
            ALTER TABLE Users ADD DemoLat float NULL;
        IF COL_LENGTH('Users', 'DemoLng') IS NULL
            ALTER TABLE Users ADD DemoLng float NULL;
        IF COL_LENGTH('Drivers', 'DemoLat') IS NULL
            ALTER TABLE Drivers ADD DemoLat float NULL;
        IF COL_LENGTH('Drivers', 'DemoLng') IS NULL
            ALTER TABLE Drivers ADD DemoLng float NULL");

    // ── DriverCommissions table (commission ledger) ───────────────────────────
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'DriverCommissions', N'U') IS NULL
        BEGIN
            CREATE TABLE [DriverCommissions] (
                [Id]               INT            NOT NULL IDENTITY(1,1),
                [DriverId]         INT            NOT NULL,
                [TripId]           INT            NOT NULL,
                [FareAmount]       DECIMAL(10,2)  NOT NULL,
                [PaymentMethod]    NVARCHAR(20)   NOT NULL,
                [CommissionAmount] DECIMAL(10,2)  NOT NULL,
                [DriverPayout]     DECIMAL(10,2)  NOT NULL,
                [Status]           NVARCHAR(20)   NOT NULL,
                [CreatedAt]        DATETIME2      NOT NULL,
                [SettledAt]        DATETIME2      NULL,
                CONSTRAINT [PK_DriverCommissions] PRIMARY KEY ([Id])
            );
            CREATE INDEX [IX_DriverCommissions_DriverId]
                ON [DriverCommissions] ([DriverId]);
            CREATE INDEX [IX_DriverCommissions_TripId]
                ON [DriverCommissions] ([TripId]);
            CREATE INDEX [IX_DriverCommissions_DriverId_Status]
                ON [DriverCommissions] ([DriverId], [Status]);
        END");

    // ── TestingLocations table (dev-only GPS override per account) ────────────
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'TestingLocations', N'U') IS NULL
        BEGIN
            CREATE TABLE [TestingLocations] (
                [Id]        INT             NOT NULL IDENTITY(1,1),
                [UserId]    INT             NULL,
                [DriverId]  INT             NULL,
                [PlaceName] NVARCHAR(400)   NOT NULL DEFAULT N'',
                [Latitude]  FLOAT           NOT NULL DEFAULT 0.0,
                [Longitude] FLOAT           NOT NULL DEFAULT 0.0,
                [UpdatedAt] DATETIME2       NOT NULL DEFAULT GETUTCDATE(),
                CONSTRAINT [PK_TestingLocations] PRIMARY KEY ([Id]),
                CONSTRAINT [CK_TestingLocation_OneAccount]
                    CHECK (([UserId] IS NOT NULL AND [DriverId] IS NULL)
                        OR ([UserId] IS NULL AND [DriverId] IS NOT NULL))
            );
            CREATE UNIQUE INDEX [IX_TestingLocations_UserId]
                ON [TestingLocations] ([UserId])
                WHERE [UserId] IS NOT NULL;
            CREATE UNIQUE INDEX [IX_TestingLocations_DriverId]
                ON [TestingLocations] ([DriverId])
                WHERE [DriverId] IS NOT NULL;
        END");

    // ── Dynamic Shared Ride payment / savings columns (schema guard) ─────────
    // Wrapped in OBJECT_ID checks so this is safe on a fresh DB before migrations run.
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'SharedRidePassengers', N'U') IS NOT NULL
        BEGIN
            IF COL_LENGTH('SharedRidePassengers', 'SavingsPercentage') IS NULL
                ALTER TABLE SharedRidePassengers ADD SavingsPercentage decimal(5,2) NOT NULL DEFAULT 0;
        END;
        IF OBJECT_ID(N'Payments', N'U') IS NOT NULL
        BEGIN
            IF COL_LENGTH('Payments', 'CurrentFare') IS NULL
                ALTER TABLE Payments ADD CurrentFare decimal(10,2) NULL;
            IF COL_LENGTH('Payments', 'Savings') IS NULL
                ALTER TABLE Payments ADD Savings decimal(10,2) NULL;
            IF COL_LENGTH('Payments', 'SavingsPercentage') IS NULL
                ALTER TABLE Payments ADD SavingsPercentage decimal(5,2) NULL;
            IF COL_LENGTH('Payments', 'PaymentAdjustmentReason') IS NULL
                ALTER TABLE Payments ADD PaymentAdjustmentReason nvarchar(100) NULL;
        END");

    // ── VehicleModels catalog + driver vehicle fields ─────────────────────────
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'VehicleModels', N'U') IS NULL
        BEGIN
            CREATE TABLE [VehicleModels] (
                [Id]        INT            NOT NULL IDENTITY(1,1),
                [Name]      NVARCHAR(100)  NOT NULL,
                [CabTypeId] INT            NOT NULL,
                [IsActive]  BIT            NOT NULL CONSTRAINT [DF_VehicleModels_IsActive] DEFAULT (1),
                CONSTRAINT [PK_VehicleModels] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_VehicleModels_CabTypes] FOREIGN KEY ([CabTypeId]) REFERENCES [CabTypes]([Id])
            );
            CREATE UNIQUE INDEX [IX_VehicleModels_Name] ON [VehicleModels] ([Name]);
            CREATE INDEX [IX_VehicleModels_CabTypeId] ON [VehicleModels] ([CabTypeId]);
        END

        IF COL_LENGTH('Drivers', 'VehicleModelId') IS NULL
            ALTER TABLE Drivers ADD VehicleModelId INT NULL;
        IF COL_LENGTH('Drivers', 'VehicleColor') IS NULL
            ALTER TABLE Drivers ADD VehicleColor NVARCHAR(40) NULL;
    ");

    // Seed default models if catalog empty (CabTypes: 1=Mini, 2=Sedan, 3=SUV)
    var modelCount = db.VehicleModels.Count();
    if (modelCount == 0 && db.CabTypes.Any())
    {
        var seeds = new (string Name, string Cat)[]
        {
            ("WagonR", "Mini"), ("Alto", "Mini"), ("Celerio", "Mini"), ("Baleno", "Mini"),
            ("i20", "Mini"), ("Swift", "Mini"), ("Santro", "Mini"), ("i10", "Mini"),
            ("Swift Dzire", "Sedan"), ("Honda City", "Sedan"), ("Hyundai Verna", "Sedan"),
            ("Skoda Slavia", "Sedan"), ("Ciaz", "Sedan"), ("Amaze", "Sedan"), ("Etios", "Sedan"),
            ("Toyota Innova", "SUV"), ("Innova", "SUV"), ("Mahindra XUV700", "SUV"),
            ("XUV700", "SUV"), ("Creta", "SUV"), ("Scorpio", "SUV"), ("Fortuner", "SUV"),
            ("Ertiga", "SUV"), ("Bolero", "SUV"), ("Safari", "SUV")
        };
        var cabs = db.CabTypes.ToDictionary(c => c.Name, c => c.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, cat) in seeds)
        {
            if (!cabs.TryGetValue(cat, out var cabId)) continue;
            if (db.VehicleModels.Any(m => m.Name == name)) continue;
            db.VehicleModels.Add(new VehicleModel { Name = name, CabTypeId = cabId, IsActive = true });
        }
        db.SaveChanges();
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

// 5. Use Session 
app.UseSession();

app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapHub<TripHub>("/tripHub");

app.Run();