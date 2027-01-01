# TrackPulse GPS — Real-Time B2B Fleet Telematics & Dispatch Platform

> **Live Demo:** (In progress) 
> *(Note: If the Azure SQL Free-tier database is auto-paused, the first load may take 15–20 seconds to wake up.)*

**TrackPulse GPS** is a real-time B2B fleet telematics, safety monitoring, and dispatch operations dashboard built for Calgary commercial and municipal fleets (inspired by enterprise platforms such as Samsara, Geotab, and AssetWorks GPS).

It combines a **.NET 10 + SignalR + SQL Server** backend with an **Angular 20 (Zoneless) + Esri ArcGIS Maps SDK** frontend to stream live road-snapped vehicle telemetry, manage full vehicle lifecycles, enforce safety-critical alert locks, rank nearest eligible dispatch candidates, and provide human-in-the-loop AI incident triage.

<img width="1865" height="1031" alt="Screenshot 2026-12-31 at 10 23 52 PM" src="https://github.com/user-attachments/assets/1ff9d7c6-c26a-41e6-be28-b5d859fe9f58" />

---

## Key Features

- **Live Road-Snapped Telemetry (SignalR):**
  - Streams 3-second telemetry updates (`FleetTelemetryBatch`) across Calgary road corridors.
  - Vehicles follow seamless, one-way **OSRM-snapped closed road loops** (`continue_straight=true`, cached locally in `Data/calgary-roads-loops.json`) to eliminate off-road shortcuts and mid-highway U-turns.
- **Full Fleet Asset Management (Real-Time CRUD):**
  - **Add, Edit, and Decommission** vehicles via accessible modals (`ESC`-to-close with in-flight mutation guards, duplicate `AssetCode` `409 Conflict` validation, and optional Calgary route loop reassignment).
  - Broadcasts `VehicleCreated`, `VehicleUpdated`, and `VehicleDeleted` events over SignalR so all connected dispatcher sessions stay in sync without page reloads.
  - Uses EF Core **set-based `ExecuteDeleteAsync()`** during vehicle decommissioning to delete accumulated telemetry history and alerts in milliseconds without loading entities into memory or blocking the telemetry coordinator lock.
- **Interactive Esri ArcGIS Map & Gradient Route Trails:**
  - Color- and shape-coded vehicle markers (`Moving`, `Idling`, `Alerting`, `Offline`) paired with toggleable KPI filter chips synchronized with the sidebar filter.
  - **200-point (~10 min) gradient breadcrumb trails** rendered with a 20-bucket opacity/width ramp and a heading-rotated directional arrowhead.
  - Circular operational **Geofence** overlays across key Calgary zones.
- **Safety-Critical Alert Lifecycle & Concurrency Control:**
  - Real-time alerts for `EngineDtc`, `Speeding`, `HarshBraking`, and `GeofenceBreach`, plus automated driver safety scoring and WCAG 2.1 AA `aria-live` screen-reader announcements for critical events.
  - Vehicles with unresolved `Critical` alerts are locked in `Alerting` status until a dispatcher resolves them (`Resolve All Alerts` → safe transition to `Idling`).
  - Backed by `FleetStateCoordinator` (`SemaphoreSlim` locking + 30-second manual-override cooldown) and frontend `pendingVehicleIds` guards to prevent REST vs. SignalR race conditions.
  - Concurrent `Alerting` cap (`maxConcurrentAlerting = 3`) prevents 24/7 fleet saturation.
- **Nearest Eligible Dispatch:**
  - Pick any point on the Calgary map to rank the closest available vehicles by Haversine distance and estimated ETA, automatically excluding `Offline` and unresolved `Critical` DTC vehicles.
- **Human-in-the-Loop AI Incident Triage:**
  - Generates a root-cause summary, recommended next action, draft driver/shop message, and cited source telemetry events—with a **$0 deterministic rule-based fallback** and strict human verification guardrails (never auto-dispatches or immobilizes vehicles).

---

## Tech Stack & Architecture

| Layer | Technology |
| :--- | :--- |
| **Frontend** | Angular 20 (Standalone, Signals, Zoneless), TypeScript, Esri ArcGIS Maps SDK (`@arcgis/core`), `@microsoft/signalr` |
| **Backend** | ASP.NET Core (.NET 10), SignalR, Entity Framework Core, Background Telemetry Simulator |
| **Database** | SQL Server 2022 (Docker local) / Azure SQL Database (Production) |
| **Testing** | MSTest (Backend), Jasmine/Karma Headless Chrome (Frontend), Playwright (E2E) |
| **CI/CD** | GitHub Actions (`.github/workflows/ci.yml` & Azure Static Web Apps CD) |
| **Cloud Hosting** | Azure App Service (Linux, .NET 10, B1 Basic), Azure Static Web Apps (Free), Azure SQL (Free Offer) |

```text
[Angular 20 + ArcGIS Map]  <── REST API + SignalR WebSockets ──>  [ASP.NET Core (.NET 10) API]
   (Azure Static Web Apps)                                            (Azure App Service)
                                                                        ├── FleetStateCoordinator
                                                                        ├── TelemetrySimulatorService
                                                                        ├── CalgaryRoadRouteProvider (OSRM Cache)
                                                                        └── EF Core ──> [Azure SQL Database]
```

---

## API & Real-Time SignalR Contract

### REST Endpoints (`/api/fleet`)

| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/vehicles` | List vehicles with optional `status` and `search` filters |
| `POST` | `/vehicles` | Register a new vehicle and spawn it onto a Calgary road loop |
| `PUT` | `/vehicles/{id}` | Update vehicle/driver metadata and optionally reassign its route loop |
| `PATCH` | `/vehicles/{id}/status` | Manually update vehicle operational status (blocked while `Alerting`) |
| `DELETE` | `/vehicles/{id}` | Decommission vehicle and bulk-delete telemetry/alerts via `ExecuteDeleteAsync` |
| `GET` | `/vehicles/{id}/breadcrumbs` | Fetch recent GPS breadcrumb trail for route rendering |
| `GET` | `/alerts` | List recent alerts with optional `status` and `severity` filters |
| `PATCH` | `/alerts/{id}/status` | Acknowledge or resolve an individual alert |
| `POST` | `/vehicles/{id}/alerts/resolve-all` | Resolve all open alerts for a vehicle and clear its `Alerting` lock |
| `GET` | `/geofences` | Retrieve Calgary operational geofence zones |
| `GET` | `/dispatch/nearest` | Rank eligible vehicles by Haversine distance & ETA to a target point |
| `POST` | `/vehicles/{id}/ai-triage` | Run human-in-the-loop AI incident triage on a vehicle |

### SignalR Hub Events (`/hubs/fleet`)
- `FleetTelemetryBatch` — 3-second batched position, speed, heading, and status snapshot.
- `VehicleCreated` / `VehicleUpdated` / `VehicleDeleted` — Real-time fleet roster synchronization.
- `AlertCreated` / `AlertUpdated` / `AlertsBatchUpdated` — Live alert feed and status sync.

---

## Project Structure

```text
trackpulse-gps/
├── .github/workflows/
│   ├── ci.yml                          # Automated Build, MSTest, Karma & Playwright E2E
│   └── azure-static-web-apps-*.yml     # Azure Static Web Apps deployment workflow
├── backend/
│   ├── TrackPulse.Api/
│   │   ├── Controllers/                # Fleet REST endpoints (CRUD, alerts, dispatch, AI triage)
│   │   ├── Data/                       # EF Core DbContext, migrations, seeder & calgary-roads-loops.json
│   │   ├── Hubs/                       # SignalR FleetHub
│   │   ├── Models/                     # Domain entities & immutable record DTOs
│   │   └── Services/                   # Simulator, GeoDispatch, OSRM Route Provider, State Coordinator
│   └── TrackPulse.Api.Tests/           # MSTest unit tests
├── frontend/
│   ├── e2e/                            # Playwright E2E specs
│   ├── public/staticwebapp.config.json # Azure Static Web Apps SPA fallback config
│   └── src/app/
│       ├── components/fleet-map/       # Esri ArcGIS MapView, markers, geofences, gradient trails
│       ├── config/                     # Local & production environment settings
│       ├── pages/live-ops/             # 3-column dispatcher workspace, CRUD modals & AI triage drawer
│       └── services/                   # FleetApiService & FleetSignalRService
├── docker-compose.yml                  # Local SQL Server 2022 container
├── AI_WORKFLOW.md                      # Engineering log of debugging & quality gates
└── README.md
```

---

## Local Development Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Node.js 22+ (or 20.19+)](https://nodejs.org/)
- [Docker Desktop](https://www.docker.com/) (or an existing SQL Server / Azure SQL instance)

### 1. Start SQL Server (Docker)
```bash
docker compose up -d
```

### 2. Run the Backend API
```bash
# Ensure DefaultConnection is configured in backend/TrackPulse.Api/appsettings.Development.json
dotnet run --project backend/TrackPulse.Api
```
The API and SignalR hub start at `http://localhost:5000` (or the port configured in `launchSettings.json`). On startup, EF Core automatically applies migrations, seeds Calgary fleet data, and loads OSRM road loops from `backend/TrackPulse.Api/Data/calgary-roads-loops.json`.

### 3. Run the Frontend App
```bash
cd frontend
npm install
npm start
```
Open `http://localhost:4200` in your browser and verify the top-right status badge shows **`SignalR: Connected`**.

---

## Automated Testing

```bash
# 1. Backend Unit Tests (MSTest)
dotnet test backend/TrackPulse.Api.Tests

# 2. Frontend Unit Tests (Angular + Jasmine on Headless Chrome)
cd frontend
npx ng test --watch=false --browsers=ChromeHeadless

# 3. End-to-End Tests (Playwright)
npm run test:e2e
```

---

## Cloud Deployment (Azure Architecture)

1. **Azure SQL Database (Free Offer):**
   - Enable *Auto-pause* to keep costs at $0 and enable *Allow Azure services and resources to access this server*.
2. **Azure App Service (Linux, .NET 10):**
   - WebSockets are enabled by default on Linux App Service (no separate toggle required).
   - Recommended SKU: **B1 Basic** with **Always On** enabled so the 3-second SignalR telemetry simulator runs reliably without F1 CPU quota throttling.
   - Configure `DefaultConnection` under *Environment variables → Connection strings* (Type: `SQLAzure`, with `Connection Timeout=60;` for auto-pause wakeups) and `AllowedOrigins__0` under *App settings* set to your Static Web App URL (no trailing slash).
   - Keep Portal *API → CORS* empty so ASP.NET Core handles `AllowCredentials()` cleanly for SignalR.
3. **Azure Static Web Apps (Free):**
   - Connect the GitHub `main` branch with `app_location: "/frontend"` and `output_location: "dist/frontend/browser"`.
   - Production builds automatically swap `app-settings.ts` with `app-settings.prod.ts` via `angular.json` `fileReplacements`.

---

## Engineering & AI Workflow Notes

See [`AI_WORKFLOW.md`](./AI_WORKFLOW.md) for a detailed breakdown of real distributed-systems and performance issues diagnosed during development—including SignalR/REST race conditions, OSRM TLS resets, mid-segment re-snapping U-turns, alert saturation, and lock contention resolved via EF Core `ExecuteDeleteAsync()`—along with the automated quality gates guarding against regressions.
