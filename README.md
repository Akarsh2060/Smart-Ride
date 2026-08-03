# SmartRide

A full-stack ride-sharing simulation platform built with ASP.NET Core 10 MVC.

![SmartRide Demo](wwwroot/images/smartride.gif)

---

## Tech Stack

| Layer | Technology |
|---|---|
| Backend | ASP.NET Core 10 MVC |
| Database | SQL Server + Entity Framework Core |
| Real-time | SignalR (live tracking, chat, notifications) |
| Maps | MapLibre GL JS + OSRM Routing + Nominatim Geocoding |
| Frontend | Bootstrap 5, SweetAlert2, Chart.js |
| Auth | Session-based with BCrypt password hashing |

---

## Features

- **Virtual GPS simulation** — set a testing location in your profile instead of using real device GPS
- **Private rides** — book a cab, get OTP-verified boarding, track driver in real time
- **AI shared ride matching** — two passengers with overlapping routes are matched automatically with dynamic fare splitting
- **Live in-trip chat** — driver and passenger message each other via SignalR
- **SOS emergency system** — passenger triggers SOS, admin is alerted instantly, saved contacts notified
- **OTP-verified boarding** — 4-digit OTP shown to passenger, driver enters it to start the trip
- **Admin dashboard** — driver verification queue, ride logs, earnings, cab management, live SOS alerts, ratings

---

## Demo Accounts

| Role | Email | Password |
|---|---|---|
| Admin | admin@smartride.com | Admin@123 |
| Driver | driver@smartride.com | Driver@123 |
| Passenger | user@smartride.com | User@123 |

> Login page has a sidebar showing all credentials — click any card to auto-fill.

---

## Local Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- SQL Server or SQL Server Express
- Git

### Steps

```bash
git clone https://github.com/Akarsh2060/Smart-Ride.git
cd Smart-Ride
```

Update the connection string in `appsettings.json`:
```json
"ConnectionStrings": {
  "DefaultConnection": "Server=localhost\\SQLEXPRESS;Database=SmartRide_DB;Trusted_Connection=True;TrustServerCertificate=True;"
}
```

Run migrations and start:
```bash
dotnet ef database update
dotnet run
```

Open `http://localhost:5000`

---

## How to Test — Private Ride

1. **Tab 1 — Driver:** log in as `driver@smartride.com` → go to Profile → set a **Testing Location** (any city) → go **Online**
2. **Tab 2 — Passenger:** log in as `user@smartride.com` → set a **Testing Location** nearby → type a destination → select cab type → click **Request Ride**
3. Driver sees the request → clicks **Accept** → car animates toward pickup
4. Passenger sees a **4-digit OTP** — share it with the driver tab
5. Driver enters the OTP → trip starts → car animates to destination
6. Driver clicks **End Ride** → payment panel opens → complete payment
7. Passenger can rate the driver after completion

---

## How to Test — Shared Ride

You need **3 browser tabs** (or 3 different browsers/incognito windows).

1. **Tab 1 — Driver:** log in, set testing location, go **Online**
2. **Tab 2 — Passenger 1:** log in as `user@smartride.com` → set testing location → enable **Shared** toggle → enter destination → **Request Ride**
3. **Tab 3 — Passenger 2:** register a new account (or use a second browser) → set a **nearby testing location** (within a few km of Passenger 1) → enable **Shared** toggle → enter a destination in a similar direction → **Request Ride**
4. The system automatically matches both passengers if routes overlap — both see a fare reduction
5. Driver accepts the shared ride — car visits both pickups in sequence
6. Each passenger gets their own OTP — driver enters each one at the respective pickup stop
7. Fares are split dynamically as passengers join — you can see the fare drop in real time on the passenger screen

> **Tip:** Use the same city for all testing locations (e.g. all in Mumbai or all in Delhi) to ensure routes overlap for matching.

---

## Simulation Notes

- **No real GPS** — location comes from Profile → Testing Location
- **No real payments** — fare and QR flows are for demonstration only
- **Ride animations** run on a simulated timer, not actual vehicle movement
- **Admin tab** optional — open `admin@smartride.com` in a 4th tab to watch live ride logs and SOS alerts

---

## Project Structure

```
Controllers/
  AccountController.cs     — login, register, OTP, password reset
  UserController.cs        — passenger dashboard, booking, SOS
  DriverController.cs      — driver dashboard, ride acceptance, OTP verification
  AdminController.cs       — admin panel, driver verification, analytics
  PaymentController.cs     — payment processing
  AIController.cs          — AI fare estimation
Models/
  TripModel.cs             — core trip entity
  UserModel.cs             — passenger/admin accounts
  DriverViewModel.cs       — driver accounts
  SharedRideGroup.cs       — shared ride group management
  SharedRidePassenger.cs   — per-passenger shared ride slot
Services/
  BCryptHashService.cs     — password hashing
  SharedRideMatchingService.cs — AI route overlap matching
  SosActivationService.cs  — SOS alert dispatch
Hubs/
  TripHub.cs               — SignalR hub for real-time events
Views/
  User/Dashboard.cshtml    — passenger booking UI + live map
  Driver/Dashboard.cshtml  — driver requests + trip management
  Admin/Dashboard.cshtml   — admin analytics panel
```

---

## License

MIT
