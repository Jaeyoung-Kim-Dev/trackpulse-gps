# AI-Assisted Engineering Workflow — TrackPulse GPS

This document records how AI coding assistants were integrated into the design, implementation, debugging, and verification of **TrackPulse GPS**, with explicit human-in-the-loop oversight.

## 1. Workflow Principles
- **Spec-First Architecture:** Domain entities, API contracts, SignalR event schemas, and WCAG 2.1 AA accessibility constraints were defined before code generation.
- **Incremental Verification:** Every backend/frontend slice was compiled, tested locally against SQL Server + SignalR + Esri ArcGIS, and reviewed via `git diff` prior to committing.
- **Human-in-the-Loop Product Guardrail:** The in-app AI Incident Triage feature strictly acts as a decision-support tool (root-cause summary + draft message + source telemetry citations) with a $0 deterministic rule-based fallback and never auto-dispatches or immobilizes vehicles.

## 2. Real Engineering Issues Caught & Resolved Through Iteration
Rather than accepting first-pass generated code, live testing uncovered five real-world distributed-systems and UX defects that were diagnosed and engineered out:

| # | Defect Observed in Live Testing | Root Cause | Final Engineering Fix |
| :--- | :--- | :--- | :--- |
| 1 | **Offline vehicles vanished** from the dashboard after the first 3-second simulator tick | `TelemetrySimulatorService` filtered out `Offline` vehicles before building `FleetTelemetryBatch` | Always include all vehicles in the live broadcast snapshot while skipping movement/telemetry writes for `Offline` assets |
| 2 | **Manual status change (`Moving`) reverted to `Idling` after ~2s** following `Resolve All Alerts` | Async race condition between REST mutations (`PATCH /status`, `resolve-alerts`) and stale 3s SignalR simulator snapshots, compounded by sequential per-alert broadcasts | Introduced `FleetStateCoordinator` (`SemaphoreSlim` locking + 30s manual-override cooldown), batched `AlertsBatchUpdated` events, and Angular `pendingVehicleIds` guard to ignore stale batches during in-flight HTTP mutations |
| 3 | **Vehicles cut across parks/buildings and made mid-highway U-turns** | Straight-line waypoint interpolation, OSRM rate-limit/TLS resets causing permanent fallback caching, and overly tight mid-segment re-snapping | Built `CalgaryRoadRouteProvider` using HTTP/1.1 non-pooled requests, `continue_straight=true` seamless closed loops cached to `Data/calgary-roads-loops.json`, and one-time startup snapping |
| 4 | **100% of fleet eventually saturated into `Alerting`** after several hours | Unbounded random critical alert generation with one-way state transition requiring manual resolution | Added a concurrent `Alerting` cap (`maxConcurrentAlerting = 3`), skipped duplicate alerts on already-alerting assets, and tuned probabilities for realistic 24/7 operation |
| 5 | **Map breadcrumb trail detached from moving vehicles** and lacked direction clarity | Breadcrumbs were fetched only once on vehicle click and rendered as a flat 30-point line | Extended history to 200 points (~10 min), synced breadcrumbs on telemetry ticks, and rendered a 20-bucket opacity/width gradient with a heading-rotated arrowhead marker |

## 3. Automated Quality Gates
- **Backend (xUnit):** Domain logic (`GeoDispatchService`, `FleetStateCoordinator`) verified on every push.
- **Frontend (Jasmine/Karma):** Component tests verify two-way KPI chip ↔ dropdown filter sync and stale SignalR batch protection with a stubbed map layer.
- **End-to-End (Playwright):** Deterministic browser tests verify alert-lock workflows, status transitions, and nearest-dispatch ranking in GitHub Actions CI.

---

### Case Study: Catching a Real-Time State Overwrite Bug in AI-Generated Code

TL;DR: Caught and fixed a cross-stack state-sync bug in AI-generated SignalR code where skipping Offline vehicles in the telemetry simulator caused the Angular Signal state overwrite (vehicles.set(batch)) to drop offline assets after the first 3-second tick.

**Issue Discovered**  
During manual end-to-end testing of the live fleet view, offline vehicles (e.g., `CGY-GAS-305`) appeared correctly on initial page load via the REST snapshot (`GET /api/fleet/vehicles`), but disappeared from the fleet list and KPI counters 3 seconds later on the first SignalR tick.

**Root Cause**  
In the initial AI-assisted implementation of `TelemetrySimulatorService.SimulateTickAsync`, an early `continue` statement was used to skip position updates and telemetry logging for `VehicleStatus.Offline` assets. Because the `VehicleDto` projection happened at the end of the loop, offline vehicles were unintentionally excluded from the SignalR `FleetTelemetryBatch` payload. On the frontend, the Angular Signal (`this.vehicles.set(batch)`) replaced the entire fleet state with the incoming batch, silently dropping all offline vehicles.

**Resolution**
- Refactored the simulator loop so that only movement, telemetry persistence, and alert generation are skipped for `Offline` vehicles, while every vehicle (deterministically sorted by `AssetCode`) remains included in the broadcast snapshot with its preserved `Offline` status and `LastSeenUtc` timestamp.
- Verified that offline assets stay visible across SignalR ticks and can be manually transitioned back to `Moving` by dispatchers.

**Key Takeaway (Human-in-the-Loop AI Review)**  
AI tools are great at scaffolding real-time pipelines quickly, but they frequently miss cross-stack state-sync edge cases (such as partial backend broadcasts paired with full-state frontend overwrites). Explicitly testing edge cases defined in the spec—like stale/offline assets—remains essential before shipping to production.