# TrackPulse GPS — Real-Time B2B Fleet Telematics & Dispatch Platform

**TrackPulse GPS** is a real-time B2B fleet telematics, safety monitoring, and dispatch operations dashboard built for Calgary commercial and municipal fleets (inspired by enterprise platforms such as Samsara, Geotab, and AssetWorks GPS).

It combines a **.NET 10 + SignalR + SQL Server** backend with an **Angular 20 (Zoneless) + Esri ArcGIS Maps SDK** frontend to stream live road-snapped vehicle telemetry, enforce safety-critical alert locks, rank nearest eligible dispatch candidates, and provide human-in-the-loop AI incident triage.

<img width="1865" height="1031" alt="Screenshot 2026-12-31 at 10 23 52 PM" src="https://github.com/user-attachments/assets/1ff9d7c6-c26a-41e6-be28-b5d859fe9f58" />

---

## Key Features

- **Live Road-Snapped Telemetry (SignalR):**
  - Streams 3-second telemetry updates (`FleetTelemetryBatch`) across Calgary road corridors.
  - Vehicles follow seamless, one-way **OSRM-snapped closed road loops** (`continue_straight=true`, cached locally in `Data/calgary-roads-loops.json`) to eliminate off-road shortcuts and mid-highway U-turns.
- **Interactive Esri ArcGIS Map & Gradient Route Trails:**
  - Color- and shape-coded vehicle markers (`Moving`, `Idling`, `Alerting`, `Offline`) designed for WCAG 2.1 AA accessibility.
  - **200-point (~10 min) gradient breadcrumb trails** rendered with a 20-bucket opacity/width ramp and a heading-rotated directional arrowhead.
  - Circular operational **Geofence** overlays across key Calgary zones.
- **Safety-Critical Alert Lifecycle & Concurrency Control:**
  - Real-time alerts for `EngineDtc`, `Speeding`, `HarshBraking`, and `GeofenceBreach`, plus automated driver safety scoring.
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
| **Database** | SQL Server / Azure SQL Database |
| **Testing** | MSTest (Backend), Jasmine/Karma Headless Chrome (Frontend), Playwright (E2E) |
| **CI/CD** | GitHub Actions (`.github/workflows/ci.yml`) |
| **Cloud Hosting** | Azure App Service (Linux, F1 Free), Azure Static Web Apps (Free), Azure SQL (Free Offer) |

```text
[Angular 20 + ArcGIS Map]  <── REST API + SignalR WebSockets ──>  [ASP.NET Core (.NET 10) API]
   (Azure Static Web Apps)                                            (Azure App Service)
                                                                        ├── FleetStateCoordinator
                                                                        ├── TelemetrySimulatorService
                                                                        ├── CalgaryRoadRouteProvider (OSRM Cache)
                                                                        └── EF Core ──> [Azure SQL Database]
```

---

## Project Structure

```text
trackpulse-gps/
├── .github/workflows/
│   └── ci.yml                          # Automated Build, MSTest, Karma & Playwright E2E
├── backend/
│   ├── TrackPulse.Api/
│   │   ├── Controllers/                # Fleet REST endpoints (vehicles, alerts, dispatch, AI triage)
│   │   ├── Data/                       # EF Core DbContext, seed data & calgary-roads-loops.json
│   │   ├── Hubs/                       # SignalR FleetHub
│   │   ├── Models/                     # Domain entities & DTOs
│   │   └── Services/                   # Simulator, GeoDispatch, OSRM Route Provider, State Coordinator
│   └── TrackPulse.Api.Tests/           # MSTest unit tests
├── frontend/
│   ├── e2e/                            # Playwright E2E specs
│   ├── public/staticwebapp.config.json # Azure Static Web Apps SPA fallback config
│   └── src/app/
│       ├── components/fleet-map/       # Esri ArcGIS MapView, markers, geofences, gradient trails
│       ├── pages/live-ops/             # 3-column dispatcher workspace & AI triage drawer
│       └── services/                   # FleetApiService & FleetSignalRService
├── AI_WORKFLOW.md                      # Engineering log of AI-assisted debugging & quality gates
└── README.md
```

---

## Local Development Setup

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Node.js 20+](https://nodejs.org/)
- SQL Server (LocalDB, Docker, or Azure SQL)

### 1. Run the Backend API
```bash
# Configure your SQL Server connection string in backend/TrackPulse.Api/appsettings.Development.json
dotnet run --project backend/TrackPulse.Api
```
The API and SignalR hub start at `http://localhost:5000` (or the port configured in `launchSettings.json`). On first startup, `CalgaryRoadRouteProvider` loads or caches OSRM road loops into `backend/TrackPulse.Api/Data/calgary-roads-loops.json`.

### 2. Run the Frontend App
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

# 2. Frontend Unit Tests (Headless Chrome)
cd frontend
npx ng test --watch=false --browsers=ChromeHeadless

# 3. End-to-End Tests (Playwright)
npm run test:e2e
```

---

## Cloud Deployment (Azure $0 Free-Tier Architecture)

1. **Azure SQL Database (Free Offer):** Enable *Auto-pause when free limit is reached* and *Allow Azure services*.
2. **Azure App Service (Linux, .NET 10, F1 Free):**
   - Enable **WebSockets = On** under *Configuration → General settings*.
   - Set `DefaultConnection` under *Connection strings* (`SQLAzure`) and `AllowedOrigins__0` under *App settings* to your Static Web App URL.
   - Keep Portal *API → CORS* empty so ASP.NET Core handles `AllowCredentials()` cleanly.
3. **Azure Static Web Apps (Free):**
   - Connect GitHub `main` branch with `app_location: "/frontend"` and `output_location: "dist/frontend/browser"`.
   - Production builds automatically swap `app-settings.ts` with `app-settings.prod.ts`.

---

## Engineering & AI Workflow Notes

See [`AI_WORKFLOW.md`](./AI_WORKFLOW.md) for a detailed breakdown of real distributed-systems bugs diagnosed during development (SignalR/REST race conditions, OSRM TLS resets, mid-segment re-snapping U-turns, and alert saturation) and how automated quality gates guard against regressions.
