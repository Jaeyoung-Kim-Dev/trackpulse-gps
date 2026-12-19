# Feature Spec 01: Live Fleet Tracking, Diagnostic Alerts & AI Triage

**Product:** TrackPulse GPS (Calgary Municipal & Commercial Fleet Operations)  
**Target Stack:** Angular 20 (Signals, Standalone, `@arcgis/core`) + .NET 10 (SignalR, EF Core, SQL Server)  
**Author:** Full Stack Developer

---

## 1. Business Context & Problem Statement

Fleet dispatchers monitor dozens to thousands of active vehicles across Calgary corridors (Deerfoot Trail, Crowchild Trail, Stoney Trail). Dispatchers need a single operational view to:

1. Track real-time vehicle location, speed, heading, and status on an Esri ArcGIS map.
2. Spot driver behavior risks (speeding, harsh braking, excessive idling) and OBD-II diagnostic trouble codes (DTCs) immediately.
3. Dispatch the closest _eligible_ vehicle to urgent jobs without sending vehicles that have critical mechanical alerts or are offline.
4. Use AI-assisted triage to summarize multi-event incidents while keeping final operational decisions strictly human-in-the-loop.

---

## 2. User Stories & Acceptance Criteria

### US-1: Real-Time Fleet Map Visibility

> **As a** Fleet Dispatcher,  
> **I want to** view live vehicle positions and movement states on an ArcGIS map updated via WebSockets,  
> **So that** I can monitor active operations without manually refreshing the page.

**Acceptance Criteria:**

- **Given** the dispatcher opens the Live Map view,  
  **When** the SignalR hub connects,  
  **Then** all active vehicles render on the Calgary map with distinct color + shape/icon indicators for `Moving`, `Idling`, `Alerting`, and `Offline` (ensuring colorblind accessibility).
- **Given** telemetry updates arrive every 2–3 seconds,  
  **When** a vehicle's coordinates change,  
  **Then** its map graphic updates in place without re-initializing the map view or resetting the user's current zoom/pan.
- **Given** a dispatcher clicks a vehicle marker on the map or in the fleet list,  
  **Then** a detail drawer opens displaying live speed, odometer, fuel/EV battery %, recent breadcrumb trail, and active alerts.

### US-2: Diagnostic & Driver Behavior Alert Workflow

> **As a** Fleet Dispatcher,  
> **I want to** filter and triage incoming alerts (`New` → `Acknowledged` → `Resolved`),  
> **So that** safety and mechanical issues are tracked to resolution.

**Acceptance Criteria:**

- **Given** a vehicle triggers a `Speeding`, `HarshBraking`, `ExcessiveIdling`, or `EngineDtc` event,  
  **When** the alert is broadcast over SignalR,  
  **Then** it appears at the top of the Alert Feed and announces critical alerts via an `aria-live="polite"` region for screen readers.
- **Given** an alert is in `New` status,  
  **When** the dispatcher clicks **Acknowledge** or **Resolve**,  
  **Then** the status persists to SQL Server via REST API and broadcasts the updated state to all connected dispatchers.

### US-3: Nearest Eligible Vehicle Dispatch & Geofencing

> **As a** Fleet Dispatcher,  
> **I want to** see Calgary operational geofences and find the nearest eligible vehicle for a job site,  
> **So that** response times are minimized safely.

**Acceptance Criteria:**

- **Given** geofence zones (e.g., Downtown Depot, North Yard, YYC Airport Hub) are configured,  
  **When** a vehicle enters or exits a zone,  
  **Then** a geofence transition event is logged.
- **Given** the dispatcher requests dispatch recommendations for a coordinate,  
  **Then** the system ranks vehicles by Haversine distance and **excludes** `Offline` vehicles or vehicles with unresolved `Critical` DTC alerts.

### US-4: Human-in-the-Loop AI Incident Triage

> **As a** Fleet Dispatcher,  
> **I want to** request an AI-generated risk summary and recommended next action for an alerting vehicle,  
> **So that** I can triage complex diagnostic + behavior patterns faster.

**Acceptance Criteria:**

- **Given** a dispatcher clicks **AI Triage Analysis** on a vehicle with alerts,  
  **Then** the backend sends only anonymized operational telemetry (no driver PII) to the LLM provider and returns: Risk Level, Root-Cause Summary, Recommended Action, and Draft Driver/Shop Message.
- **Given** AI output may be imperfect,  
  **Then** the UI displays the exact source events used, a disclaimer banner, and **never** auto-dispatches or auto-resolves alerts without explicit dispatcher confirmation.

---

## 3. Edge Cases, Empty States & Resilience (BA / UX Review)

1. **SignalR Connection Drop:** Display a non-blocking sticky banner (`Reconnecting to live telemetry...`) with automatic exponential backoff retry; once reconnected, fetch a full state snapshot via REST to avoid missed alerts.
2. **Stale GPS Signal (Offline Detection):** If a vehicle has not reported telemetry for > 60 seconds, mark it `Offline` with a "Last seen X min ago" timestamp instead of showing misleading live speed.
3. **Alert Flood / UI Performance:** Batch or throttle rapid UI list updates on the Angular client so 50+ simultaneous events do not freeze map interaction.
4. **Empty & Error States:**
   - No alerts matching filter → Clear empty state with a 1-click "Reset Filters" action.
   - ArcGIS basemap/API key failure → Graceful fallback error card with retry button instead of a blank white canvas.
   - AI API quota exceeded or unavailable → Fallback deterministic rule-based summary with a clear "AI unavailable — showing rule-based triage" badge.
5. **Accessibility (WCAG 2.1 AA):** Keyboard-navigable fleet list and alert drawer, focus management when opening/closing drawers, semantic landmarks, and non-color-only status badges.
