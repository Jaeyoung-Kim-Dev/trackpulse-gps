import { CommonModule } from '@angular/common';
import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { FleetMapComponent } from '../../components/fleet-map/fleet-map.component';
import {
  AiTriageResultDto,
  AlertDto,
  AlertSeverity,
  AlertStatus,
  CreateVehicleRequest,
  DispatchCandidateDto,
  GeofenceZone,
  TelemetryBreadcrumb,
  UpdateVehicleRequest,
  VehicleDto,
  VehicleStatus,
} from '../../models/fleet.models';
import { FleetApiService } from '../../services/fleet-api.service';
import { FleetSignalRService } from '../../services/fleet-signalr.service';

@Component({
  selector: 'app-live-ops',
  standalone: true,
  imports: [CommonModule, FormsModule, FleetMapComponent],
  host: {
    '(document:keydown.escape)': 'onEscapeKey()',
  },
  template: `
    <div class="ops-layout">
      <!-- Screen-reader live announcements for critical alerts (WCAG 2.1 AA) -->
      <div class="sr-only" aria-live="polite" aria-atomic="true">
        {{ screenReaderAnnouncement() }}
      </div>

      <!-- Top Header Bar -->
      <header class="topbar">
        <div class="brand-group">
          <span class="brand-title">TrackPulse GPS</span>
          <span class="brand-pill">Calgary Live Telematics</span>
        </div>

        <div class="kpi-strip" role="group" aria-label="Filter fleet by status">
          <button
            type="button"
            class="kpi-chip kpi-btn chip-blue"
            [class.active]="statusFilter() === ''"
            [attr.aria-pressed]="statusFilter() === ''"
            (click)="filterByStatus('')"
          >
            All: {{ totalCount() }}
          </button>
          <button
            type="button"
            class="kpi-chip kpi-btn chip-green"
            [class.active]="statusFilter() === 'Moving'"
            [attr.aria-pressed]="statusFilter() === 'Moving'"
            (click)="filterByStatus('Moving')"
          >
            Moving: {{ movingCount() }}
          </button>
          <button
            type="button"
            class="kpi-chip kpi-btn chip-amber"
            [class.active]="statusFilter() === 'Idling'"
            [attr.aria-pressed]="statusFilter() === 'Idling'"
            (click)="filterByStatus('Idling')"
          >
            Idling: {{ idlingCount() }}
          </button>
          <button
            type="button"
            class="kpi-chip kpi-btn chip-red"
            [class.active]="statusFilter() === 'Alerting'"
            [attr.aria-pressed]="statusFilter() === 'Alerting'"
            (click)="filterByStatus('Alerting')"
          >
            Alerting: {{ alertingCount() }}
          </button>
          <button
            type="button"
            class="kpi-chip kpi-btn chip-gray"
            [class.active]="statusFilter() === 'Offline'"
            [attr.aria-pressed]="statusFilter() === 'Offline'"
            (click)="filterByStatus('Offline')"
          >
            Offline: {{ offlineCount() }}
          </button>
          <span
            class="kpi-chip"
            [class.chip-green]="signalR.connectionState() === 'Connected'"
            [class.chip-amber]="signalR.connectionState() === 'Reconnecting'"
            [class.chip-red]="signalR.connectionState() === 'Disconnected'"
          >
            SignalR: {{ signalR.connectionState() }}
          </span>
        </div>

        <button
          class="btn"
          [class.btn-primary]="!dispatchMode()"
          [class.btn-purple]="dispatchMode()"
          (click)="toggleDispatchMode()"
        >
          {{ dispatchMode() ? 'Exit Dispatch Mode' : 'Dispatch Nearest Vehicle' }}
        </button>
      </header>

      <!-- SignalR Connection Resilience Banner (Spec Edge Case #1) -->
      @if (signalR.connectionState() !== 'Connected') {
        <div class="reconnect-banner" role="status">
          <span>
            {{
              signalR.connectionState() === 'Reconnecting'
                ? 'Reconnecting to live telemetry stream...'
                : 'Live telemetry disconnected. Showing last known positions.'
            }}
          </span>
          <button class="btn btn-secondary btn-sm" (click)="refreshAllSnapshots()">
            Refresh Snapshot
          </button>
        </div>
      }

      @if (errorMessage(); as err) {
        <div class="error-banner" role="alert">
          <span>{{ err }}</span>
          <button class="btn btn-secondary btn-sm" (click)="errorMessage.set(null)">Dismiss</button>
        </div>
      }

      <!-- Main 3-Column Operational Workspace -->
      <div class="workspace-grid">
        <!-- Left Sidebar: Fleet Vehicle List -->
        <aside class="panel fleet-panel" aria-label="Fleet vehicles">
          <div class="panel-header">
            <h2>Fleet ({{ filteredVehicles().length }})</h2>
            <button
              type="button"
              class="btn btn-primary btn-xs"
              (click)="openAddVehicleModal()"
            >
              + Add
            </button>
          </div>

          <div class="panel-filters">
            <input
              type="text"
              class="input"
              placeholder="Search asset, vehicle, driver..."
              aria-label="Search fleet vehicles"
              [ngModel]="searchTerm()"
              (ngModelChange)="searchTerm.set($event)"
            />
            <select
              class="input"
              aria-label="Filter vehicles by status"
              [ngModel]="statusFilter()"
              (ngModelChange)="statusFilter.set($event)"
            >
              <option value="">All Statuses</option>
              <option value="Moving">Moving</option>
              <option value="Idling">Idling</option>
              <option value="Alerting">Alerting</option>
              <option value="Offline">Offline</option>
            </select>
          </div>

          <div class="scroll-list">
            @if (filteredVehicles().length === 0) {
              <div class="empty-box">
                <p>No vehicles match your filters.</p>
                <button class="btn btn-secondary btn-sm" (click)="resetVehicleFilters()">
                  Reset Filters
                </button>
              </div>
            } @else {
              @for (v of filteredVehicles(); track v.id) {
                <button
                  type="button"
                  class="vehicle-row"
                  [class.selected]="selectedVehicleId() === v.id"
                  (click)="selectVehicle(v.id)"
                >
                  <div class="row-top">
                    <strong>{{ v.assetCode }}</strong>
                    <span class="badge" [ngClass]="'badge-' + v.status.toLowerCase()">
                      {{ v.status }}
                    </span>
                  </div>
                  <div class="row-sub">{{ v.name }} &bull; {{ v.driverName }}</div>
                  <div class="row-meta">
                    <span>{{ v.speedKmh | number: '1.0-0' }} km/h</span>
                    <span>{{ v.fuelType }} {{ v.fuelOrBatteryPercent | number: '1.0-0' }}%</span>
                    <span>Safety: {{ v.safetyScore }}</span>
                  </div>
                </button>
              }
            }
          </div>
        </aside>

        <!-- Center: Esri ArcGIS Interactive Map -->
        <main class="map-panel">
          <app-fleet-map
            [vehicles]="filteredVehicles()"
            [geofences]="geofences()"
            [breadcrumbs]="breadcrumbs()"
            [selectedVehicleId]="selectedVehicleId()"
            [dispatchMode]="dispatchMode()"
            [dispatchTarget]="dispatchTarget()"
            (vehicleSelected)="selectVehicle($event)"
            (dispatchPointPicked)="onDispatchPointPicked($event)"
          />
        </main>

        <!-- Right Panel: Alerts Feed & Nearest Dispatch -->
        <aside class="panel right-panel" aria-label="Alerts and Dispatch">
          <div class="tab-bar" role="tablist">
            <button
              role="tab"
              [attr.aria-selected]="rightTab() === 'alerts'"
              [class.active]="rightTab() === 'alerts'"
              (click)="rightTab.set('alerts')"
            >
              Alerts ({{ openAlertsCount() }})
            </button>
            <button
              role="tab"
              [attr.aria-selected]="rightTab() === 'dispatch'"
              [class.active]="rightTab() === 'dispatch'"
              (click)="rightTab.set('dispatch')"
            >
              Nearest Dispatch
            </button>
          </div>

          @if (rightTab() === 'alerts') {
            <div class="panel-filters">
              <select
                class="input"
                aria-label="Filter alerts by status"
                [ngModel]="alertStatusFilter()"
                (ngModelChange)="alertStatusFilter.set($event)"
              >
                <option value="">All Alert Statuses</option>
                <option value="New">New</option>
                <option value="Acknowledged">Acknowledged</option>
                <option value="Resolved">Resolved</option>
              </select>
              <select
                class="input"
                aria-label="Filter alerts by severity"
                [ngModel]="alertSeverityFilter()"
                (ngModelChange)="alertSeverityFilter.set($event)"
              >
                <option value="">All Severities</option>
                <option value="Critical">Critical</option>
                <option value="Warning">Warning</option>
                <option value="Info">Info</option>
              </select>
            </div>

            <div class="scroll-list">
              @if (filteredAlerts().length === 0) {
                <div class="empty-box">
                  <p>No alerts matching current filters.</p>
                  <button class="btn btn-secondary btn-sm" (click)="resetAlertFilters()">
                    Reset Filters
                  </button>
                </div>
              } @else {
                @for (a of filteredAlerts(); track a.id) {
                  <div
                    class="alert-card"
                    [ngClass]="'sev-' + a.severity.toLowerCase()"
                    [class.is-resolved]="a.status === 'Resolved'"
                  >
                    <div class="row-top">
                      <button class="link-btn" (click)="selectVehicle(a.vehicleId)">
                        <strong>{{ a.vehicleAssetCode }}</strong>
                      </button>
                      <span class="badge" [ngClass]="'badge-' + a.severity.toLowerCase()">
                        {{ a.severity }} &bull; {{ a.type }}
                      </span>
                    </div>
                    @if (a.diagnosticCode) {
                      <div class="dtc-code">DTC: {{ a.diagnosticCode }}</div>
                    }
                    <p class="alert-msg">{{ a.message }}</p>
                    <div class="alert-footer">
                      <span class="muted">{{ a.createdAtUtc | date: 'shortTime' }} &bull; {{ a.status }}</span>
                      <div class="btn-group">
                        @if (a.status === 'New') {
                          <button
                            class="btn btn-secondary btn-xs"
                            [disabled]="isVehiclePending(a.vehicleId)"
                            (click)="updateAlert(a.id, a.vehicleId, 'Acknowledged')"
                          >
                            Acknowledge
                          </button>
                        }
                        @if (a.status !== 'Resolved') {
                          <button
                            class="btn btn-primary btn-xs"
                            [disabled]="isVehiclePending(a.vehicleId)"
                            (click)="updateAlert(a.id, a.vehicleId, 'Resolved')"
                          >
                            Resolve
                          </button>
                        }
                      </div>
                    </div>
                  </div>
                }
              }
            </div>
          } @else {
            <div class="scroll-list dispatch-box">
              @if (!dispatchTarget()) {
                <div class="empty-box">
                  <p>Click <strong>Dispatch Nearest Vehicle</strong> and pick a point on the map to rank eligible vehicles.</p>
                  <button class="btn btn-primary btn-sm" (click)="runSampleDowntownDispatch()">
                    Test Downtown Calgary Dispatch
                  </button>
                </div>
              } @else {
                <p class="muted" style="margin-bottom: 10px;">
                  Target: {{ dispatchTarget()!.lat }}, {{ dispatchTarget()!.lon }}<br />
                  <small>Automatically excludes Offline and unresolved Critical DTC vehicles.</small>
                </p>

                @for (c of dispatchCandidates(); track c.vehicleId) {
                  <div class="dispatch-card">
                    <div class="row-top">
                      <strong>{{ c.assetCode }}</strong>
                      <span class="badge badge-moving">{{ c.distanceKm }} km (~{{ c.estimatedEtaMinutes }} min)</span>
                    </div>
                    <div class="row-sub">{{ c.vehicleName }} &bull; {{ c.driverName }}</div>
                    <div class="row-meta">
                      <span>Status: {{ c.status }}</span>
                      <span>Safety: {{ c.safetyScore }}/100</span>
                    </div>
                    <button
                      class="btn btn-secondary btn-xs"
                      style="margin-top: 6px;"
                      (click)="selectVehicle(c.vehicleId)"
                    >
                      Inspect on Map
                    </button>
                  </div>
                }
              }
            </div>
          }
        </aside>
      </div>

      <!-- Selected Vehicle Detail & Human-in-the-Loop AI Triage Drawer -->
      @if (selectedVehicle(); as v) {
        <section class="detail-drawer" aria-label="Selected vehicle telemetry and AI triage">
          <div class="drawer-header">
            <div>
              <div class="row-top">
                <h3>{{ v.assetCode }} — {{ v.name }}</h3>
                <span class="badge" [ngClass]="'badge-' + v.status.toLowerCase()">
                  {{ v.status }}
                </span>
              </div>
              <p class="muted">
                Driver: {{ v.driverName }} &bull; Speed: {{ v.speedKmh | number: '1.0-0' }} km/h &bull;
                Odometer: {{ v.odometerKm | number }} km &bull;
                {{ v.fuelType }}: {{ v.fuelOrBatteryPercent | number: '1.0-0' }}% &bull;
                Last seen: {{ v.lastSeenUtc | date: 'mediumTime' }}
              </p>
            </div>

            <div class="btn-group">
              @if (v.status === 'Alerting') {
                <button
                  class="btn btn-secondary btn-sm"
                  [disabled]="isVehiclePending(v.id)"
                  (click)="resolveAllAlertsForVehicle(v.id)"
                >
                  {{ isVehiclePending(v.id) ? 'Resolving...' : 'Resolve All Alerts (' + v.activeAlertCount + ')' }}
                </button>
              }
              <select
                class="input"
                style="width: auto;"
                aria-label="Change vehicle status"
                [disabled]="v.status === 'Alerting' || isVehiclePending(v.id)"
                [title]="v.status === 'Alerting' ? 'Resolve all critical alerts for this vehicle first' : 'Change vehicle status'"
                [ngModel]="v.status"
                (ngModelChange)="changeVehicleStatus(v.id, $event)"
              >
                @if (v.status === 'Alerting') {
                  <option value="Alerting" disabled>Alerting (Resolve Alerts)</option>
                }
                <option value="Moving">Moving</option>
                <option value="Idling">Idling</option>
                <option value="Offline">Offline</option>
              </select>
              <button
                class="btn btn-primary btn-sm"
                [disabled]="triageLoading()"
                (click)="runAiTriage(v.id)"
              >
                {{ triageLoading() ? 'Analyzing...' : 'AI Triage Analysis' }}
              </button>
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [disabled]="isVehiclePending(v.id)"
                (click)="openEditVehicleModal(v)"
              >
                Edit
              </button>
              <button
                type="button"
                class="btn btn-danger btn-sm"
                [disabled]="isVehiclePending(v.id)"
                (click)="openDecommissionModal(v)"
              >
                Decommission
              </button>
              <button class="btn btn-secondary btn-sm" (click)="closeDrawer()">Close</button>
            </div>
          </div>

          @if (triageResult(); as ai) {
            <div class="ai-card">
              <div class="row-top">
                <strong>AI Incident Triage — Risk: {{ ai.riskLevel }}</strong>
                <span class="badge" [class.badge-warning]="ai.isRuleBasedFallback" [class.badge-moving]="!ai.isRuleBasedFallback">
                  {{ ai.isRuleBasedFallback ? 'Rule-Based Fallback ($0 Local)' : 'LLM Powered' }}
                </span>
              </div>
              <p class="ai-disclaimer">
                Human-in-the-loop verification required: AI recommendations never auto-dispatch or immobilize vehicles.
              </p>
              <div class="ai-grid">
                <div>
                  <span class="ai-label">Root-Cause Summary</span>
                  <p>{{ ai.rootCauseSummary }}</p>
                </div>
                <div>
                  <span class="ai-label">Recommended Next Action</span>
                  <p>{{ ai.recommendedAction }}</p>
                </div>
                <div>
                  <span class="ai-label">Draft Driver / Shop Message</span>
                  <p class="draft-box">{{ ai.draftMessage }}</p>
                </div>
              </div>
              <details class="source-details">
                <summary>Source Telemetry Events ({{ ai.sourceEvents.length }})</summary>
                <ul>
                  @for (ev of ai.sourceEvents; track $index) {
                    <li>{{ ev }}</li>
                  }
                </ul>
              </details>
            </div>
          }
        </section>
      }

      <!-- Add / Edit Vehicle Modal -->
      @if (showAddModal()) {
        <div
          class="modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="vehicle-modal-title"
          (click)="closeAddVehicleModal()"
        >
          <div class="modal-card" (click)="$event.stopPropagation()">
            <div class="modal-header">
              <h3 id="vehicle-modal-title">
                {{ editingVehicleId() !== null ? 'Edit Fleet Vehicle' : 'Add Fleet Vehicle' }}
              </h3>
              <button
                type="button"
                class="btn btn-secondary btn-xs"
                (click)="closeAddVehicleModal()"
              >
                Close
              </button>
            </div>

            @if (addVehicleError(); as modalErr) {
              <div class="modal-error" role="alert">{{ modalErr }}</div>
            }

            <form class="modal-form" (ngSubmit)="submitNewVehicle()">
              <div class="form-grid">
                <label class="form-field">
                  <span>Asset Code *</span>
                  <input
                    type="text"
                    class="input"
                    name="assetCode"
                    required
                    placeholder="e.g. CGY-EV-305"
                    [(ngModel)]="newVehicleForm.assetCode"
                  />
                </label>

                <label class="form-field">
                  <span>Fuel / Powertrain</span>
                  <select class="input" name="fuelType" [(ngModel)]="newVehicleForm.fuelType">
                    <option value="EV">EV</option>
                    <option value="Diesel">Diesel</option>
                    <option value="Gasoline">Gasoline</option>
                    <option value="Hybrid">Hybrid</option>
                  </select>
                </label>

                <label class="form-field form-field-full">
                  <span>Vehicle Model / Name *</span>
                  <input
                    type="text"
                    class="input"
                    name="name"
                    required
                    placeholder="e.g. Ford E-Transit Cargo"
                    [(ngModel)]="newVehicleForm.name"
                  />
                </label>

                <label class="form-field form-field-full">
                  <span>Driver Name *</span>
                  <input
                    type="text"
                    class="input"
                    name="driverName"
                    required
                    placeholder="e.g. Alex Kim"
                    [(ngModel)]="newVehicleForm.driverName"
                  />
                </label>

                <label class="form-field" [class.form-field-full]="editingVehicleId() !== null">
                  <span>Calgary Route Loop</span>
                  <select class="input" name="routeIndex" [(ngModel)]="newVehicleForm.routeIndex">
                    @if (editingVehicleId() !== null) {
                      <option [ngValue]="null">Keep current route</option>
                    }
                    <option [ngValue]="0">Loop #1</option>
                    <option [ngValue]="1">Loop #2</option>
                    <option [ngValue]="2">Loop #3</option>
                    <option [ngValue]="3">Loop #4</option>
                    <option [ngValue]="4">Loop #5</option>
                  </select>
                </label>

                @if (editingVehicleId() === null) {
                  <label class="form-field">
                    <span>Initial Status</span>
                    <select class="input" name="status" [(ngModel)]="newVehicleForm.status">
                      <option value="Moving">Moving</option>
                      <option value="Idling">Idling</option>
                      <option value="Offline">Offline</option>
                    </select>
                  </label>
                }

                <label class="form-field">
                  <span>Fuel / Battery (%)</span>
                  <input
                    type="number"
                    class="input"
                    name="fuelOrBatteryPercent"
                    min="10"
                    max="100"
                    [(ngModel)]="newVehicleForm.fuelOrBatteryPercent"
                  />
                </label>

                <label class="form-field">
                  <span>Odometer (km)</span>
                  <input
                    type="number"
                    class="input"
                    name="odometerKm"
                    min="0"
                    [(ngModel)]="newVehicleForm.odometerKm"
                  />
                </label>
              </div>

              <div class="modal-actions">
                <button
                  type="button"
                  class="btn btn-secondary btn-sm"
                  (click)="closeAddVehicleModal()"
                >
                  Cancel
                </button>
                <button
                  type="submit"
                  class="btn btn-primary btn-sm"
                  [disabled]="addingVehicle()"
                >
                  @if (editingVehicleId() !== null) {
                    {{ addingVehicle() ? 'Saving...' : 'Save Changes' }}
                  } @else {
                    {{ addingVehicle() ? 'Adding...' : 'Add to Fleet' }}
                  }
                </button>
              </div>
            </form>
          </div>
        </div>
      }

      <!-- Decommission Confirmation Modal -->
      @if (decommissionTarget(); as target) {
        <div
          class="modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="decommission-modal-title"
          (click)="closeDecommissionModal()"
        >
          <div class="modal-card modal-card-sm" (click)="$event.stopPropagation()">
            <div class="modal-header">
              <h3 id="decommission-modal-title">Decommission Vehicle</h3>
              <button
                type="button"
                class="btn btn-secondary btn-xs"
                (click)="closeDecommissionModal()"
              >
                Close
              </button>
            </div>

            <p class="modal-body-text">
              Are you sure you want to permanently remove
              <strong>{{ target.assetCode }}</strong> ({{ target.name }}) driven by
              <strong>{{ target.driverName }}</strong>?
            </p>

            @if (target.activeAlertCount > 0) {
              <div class="modal-warning" role="status">
                This asset currently has {{ target.activeAlertCount }} active alert(s). All associated
                alerts and telemetry history will also be removed.
              </div>
            }

            @if (decommissionError(); as delErr) {
              <div class="modal-error" role="alert">{{ delErr }}</div>
            }

            <div class="modal-actions">
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                (click)="closeDecommissionModal()"
              >
                Cancel
              </button>
              <button
                type="button"
                class="btn btn-danger btn-sm"
                [disabled]="decommissioning()"
                (click)="confirmDecommission()"
              >
                {{ decommissioning() ? 'Decommissioning...' : 'Confirm Decommission' }}
              </button>
            </div>
          </div>
        </div>
      }
    </div>
  `,
})
export class LiveOpsComponent implements OnInit, OnDestroy {
  private readonly api = inject(FleetApiService);
  readonly signalR = inject(FleetSignalRService);

  vehicles = signal<VehicleDto[]>([]);
  alerts = signal<AlertDto[]>([]);
  geofences = signal<GeofenceZone[]>([]);
  breadcrumbs = signal<TelemetryBreadcrumb[]>([]);
  dispatchCandidates = signal<DispatchCandidateDto[]>([]);

  selectedVehicleId = signal<number | null>(null);
  pendingVehicleIds = signal<Set<number>>(new Set());
  dispatchMode = signal(false);
  dispatchTarget = signal<{ lat: number; lon: number } | null>(null);
  rightTab = signal<'alerts' | 'dispatch'>('alerts');

  // Filter signals
  searchTerm = signal('');
  statusFilter = signal<VehicleStatus | ''>('');
  alertStatusFilter = signal<AlertStatus | ''>('');
  alertSeverityFilter = signal<AlertSeverity | ''>('');

  // AI Triage & Feedback state
  triageResult = signal<AiTriageResultDto | null>(null);
  triageLoading = signal(false);
  errorMessage = signal<string | null>(null);
  screenReaderAnnouncement = signal('');

  // Add / Edit Vehicle modal state
  showAddModal = signal(false);
  editingVehicleId = signal<number | null>(null);
  addingVehicle = signal(false);
  addVehicleError = signal<string | null>(null);
  newVehicleForm: Omit<CreateVehicleRequest, 'routeIndex'> & { routeIndex: number | null } =
    this.createEmptyVehicleForm();

  // Decommission confirmation modal state
  decommissionTarget = signal<VehicleDto | null>(null);
  decommissioning = signal(false);
  decommissionError = signal<string | null>(null);

  // Derived Signals (Angular 20 computed)
  totalCount = computed(() => this.vehicles().length);
  movingCount = computed(() => this.vehicles().filter((v) => v.status === 'Moving').length);
  idlingCount = computed(() => this.vehicles().filter((v) => v.status === 'Idling').length);
  alertingCount = computed(() => this.vehicles().filter((v) => v.status === 'Alerting').length);
  offlineCount = computed(() => this.vehicles().filter((v) => v.status === 'Offline').length);
  openAlertsCount = computed(() => this.alerts().filter((a) => a.status !== 'Resolved').length);

  selectedVehicle = computed(() => {
    const id = this.selectedVehicleId();
    return id ? this.vehicles().find((v) => v.id === id) ?? null : null;
  });

  filteredVehicles = computed(() => {
    const term = this.searchTerm().trim().toLowerCase();
    const status = this.statusFilter();

    return this.vehicles().filter((v) => {
      if (status && v.status !== status) return false;
      if (!term) return true;
      return (
        v.assetCode.toLowerCase().includes(term) ||
        v.name.toLowerCase().includes(term) ||
        v.driverName.toLowerCase().includes(term)
      );
    });
  });

  filteredAlerts = computed(() => {
    const status = this.alertStatusFilter();
    const severity = this.alertSeverityFilter();

    return this.alerts().filter((a) => {
      if (status && a.status !== status) return false;
      if (severity && a.severity !== severity) return false;
      return true;
    });
  });

  constructor() {
    this.signalR.telemetryBatch$.pipe(takeUntilDestroyed()).subscribe((batch) => {
      const pending = this.pendingVehicleIds();
      if (pending.size === 0) {
        this.vehicles.set(batch);
      } else {
        // Skip overwriting vehicles with in-flight HTTP mutations to avoid stale tick rollback
        const currentById = new Map(this.vehicles().map((v) => [v.id, v]));
        this.vehicles.set(
          batch.map((incoming) =>
            pending.has(incoming.id) ? (currentById.get(incoming.id) ?? incoming) : incoming
          )
        );
      }

      // Keep the selected vehicle's blue Route Trail synced in real time
      const selectedId = this.selectedVehicleId();
      if (selectedId !== null) {
        this.api.getBreadcrumbs(selectedId).subscribe({
          next: (pts) => this.breadcrumbs.set(pts),
        });
      }
    });

    this.signalR.alertCreated$.pipe(takeUntilDestroyed()).subscribe((alert) => {
      this.alerts.update((list) => [alert, ...list].slice(0, 60));
      if (alert.severity === 'Critical') {
        this.screenReaderAnnouncement.set(
          `Critical alert for ${alert.vehicleAssetCode}: ${alert.message}`
        );
      }
    });

    this.signalR.alertUpdated$.pipe(takeUntilDestroyed()).subscribe((updated) => {
      this.alerts.update((list) => list.map((a) => (a.id === updated.id ? updated : a)));
    });

    this.signalR.alertsBatchUpdated$.pipe(takeUntilDestroyed()).subscribe((updatedList) => {
      const byId = new Map(updatedList.map((a) => [a.id, a]));
      this.alerts.update((list) => list.map((a) => byId.get(a.id) ?? a));
    });

    this.signalR.vehicleCreated$.pipe(takeUntilDestroyed()).subscribe((created) => {
      this.upsertVehicle(created);
    });

    this.signalR.vehicleUpdated$.pipe(takeUntilDestroyed()).subscribe((updated) => {
      this.vehicles.update((list) =>
        list.map((v) => (v.id === updated.id ? updated : v))
      );
    });

    this.signalR.vehicleUpdated$.pipe(takeUntilDestroyed()).subscribe((updated) => {
      this.upsertVehicle(updated);
      this.syncVehicleMetadataInAlerts(updated);
    });

    this.signalR.vehicleDeleted$.pipe(takeUntilDestroyed()).subscribe((vehicleId) => {
      this.removeVehicleFromState(vehicleId);
    });

    this.signalR.reconnected$.pipe(takeUntilDestroyed()).subscribe(() => {
      this.refreshAllSnapshots();
    });
  }

  ngOnInit(): void {
    this.refreshAllSnapshots();
    this.signalR.start();
  }

  ngOnDestroy(): void {
    this.signalR.stop();
  }

  refreshAllSnapshots(): void {
    this.api.getVehicles().subscribe({
      next: (list) => this.vehicles.set(list),
      error: () => this.errorMessage.set('Failed to load live vehicles from backend.'),
    });

    this.api.getAlerts().subscribe({
      next: (list) => this.alerts.set(list),
      error: () => this.errorMessage.set('Failed to load fleet alerts.'),
    });

    this.api.getGeofences().subscribe({
      next: (zones) => this.geofences.set(zones),
    });
  }

  selectVehicle(vehicleId: number): void {
    this.selectedVehicleId.set(vehicleId);
    this.triageResult.set(null);
    this.api.getBreadcrumbs(vehicleId).subscribe({
      next: (pts) => this.breadcrumbs.set(pts),
    });
  }

  closeDrawer(): void {
    this.selectedVehicleId.set(null);
    this.breadcrumbs.set([]);
    this.triageResult.set(null);
  }

  toggleDispatchMode(): void {
    this.dispatchMode.update((v) => !v);
    if (this.dispatchMode()) {
      this.rightTab.set('dispatch');
    }
  }

  onDispatchPointPicked(point: { lat: number; lon: number }): void {
    this.dispatchTarget.set(point);
    this.rightTab.set('dispatch');
    this.api.getNearestDispatch(point.lat, point.lon).subscribe({
      next: (candidates) => this.dispatchCandidates.set(candidates),
      error: () => this.errorMessage.set('Failed to calculate nearest dispatch candidates.'),
    });
  }

  runSampleDowntownDispatch(): void {
    this.onDispatchPointPicked({ lat: 51.0486, lon: -114.0708 });
  }

  isVehiclePending(vehicleId: number): boolean {
    return this.pendingVehicleIds().has(vehicleId);
  }

  private setVehiclePending(vehicleId: number, isPending: boolean): void {
    this.pendingVehicleIds.update((set) => {
      const next = new Set(set);
      if (isPending) next.add(vehicleId);
      else next.delete(vehicleId);
      return next;
    });
  }

  updateAlert(alertId: number, vehicleId: number, status: AlertStatus): void {
    this.setVehiclePending(vehicleId, true);
    this.api
      .updateAlertStatus(alertId, status)
      .pipe(finalize(() => this.setVehiclePending(vehicleId, false)))
      .subscribe({
        next: (updated) => {
          this.alerts.update((list) => list.map((a) => (a.id === updated.id ? updated : a)));
        },
        error: () => this.errorMessage.set('Failed to update alert status.'),
      });
  }

  resolveAllAlertsForVehicle(vehicleId: number): void {
    this.setVehiclePending(vehicleId, true);
    this.api
      .resolveAllVehicleAlerts(vehicleId)
      .pipe(finalize(() => this.setVehiclePending(vehicleId, false)))
      .subscribe({
        next: (updated) => {
          this.vehicles.update((list) =>
            list.map((v) => (v.id === updated.id ? updated : v))
          );
        },
        error: () => this.errorMessage.set('Failed to resolve vehicle alerts.'),
      });
  }

  changeVehicleStatus(vehicleId: number, status: VehicleStatus): void {
    this.setVehiclePending(vehicleId, true);
    this.api
      .updateVehicleStatus(vehicleId, status)
      .pipe(finalize(() => this.setVehiclePending(vehicleId, false)))
      .subscribe({
        next: (updated) => {
          this.vehicles.update((list) =>
            list.map((v) => (v.id === updated.id ? updated : v))
          );
        },
        error: () => this.errorMessage.set('Failed to update vehicle status.'),
      });
  }

  runAiTriage(vehicleId: number): void {
    this.triageLoading.set(true);
    this.api.runAiTriage(vehicleId).subscribe({
      next: (res) => {
        this.triageResult.set(res);
        this.triageLoading.set(false);
      },
      error: () => {
        this.errorMessage.set('AI triage request failed.');
        this.triageLoading.set(false);
      },
    });
  }

  filterByStatus(status: VehicleStatus | ''): void {
    // Clicking the currently active status chip toggles back to All
    if (status !== '' && this.statusFilter() === status) {
      this.statusFilter.set('');
      return;
    }
    this.statusFilter.set(status);
  }

  resetVehicleFilters(): void {
    this.searchTerm.set('');
    this.statusFilter.set('');
  }

  resetAlertFilters(): void {
    this.alertStatusFilter.set('');
    this.alertSeverityFilter.set('');
  }

  private createEmptyVehicleForm(): CreateVehicleRequest {
    return {
      assetCode: '',
      name: '',
      driverName: '',
      fuelType: 'EV',
      routeIndex: 0,
      status: 'Moving',
      fuelOrBatteryPercent: 95,
      odometerKm: 1200,
    };
  }

  private upsertVehicle(vehicle: VehicleDto): void {
    this.vehicles.update((list) => {
      const exists = list.some((v) => v.id === vehicle.id);
      const next = exists
        ? list.map((v) => (v.id === vehicle.id ? vehicle : v))
        : [...list, vehicle];
      return next.sort((a, b) => a.assetCode.localeCompare(b.assetCode));
    });
  }

  private syncVehicleMetadataInAlerts(vehicle: VehicleDto): void {
    this.alerts.update((list) =>
      list.map((a) =>
        a.vehicleId === vehicle.id
          ? { ...a, vehicleAssetCode: vehicle.assetCode, vehicleName: vehicle.name }
          : a
      )
    );
  }

  private removeVehicleFromState(vehicleId: number): void {
    this.vehicles.update((list) => list.filter((v) => v.id !== vehicleId));
    this.alerts.update((list) => list.filter((a) => a.vehicleId !== vehicleId));
    this.dispatchCandidates.update((list) => list.filter((c) => c.vehicleId !== vehicleId));
    if (this.selectedVehicleId() === vehicleId) {
      this.closeDrawer();
    }
  }

  openAddVehicleModal(): void {
    this.editingVehicleId.set(null);
    this.newVehicleForm = this.createEmptyVehicleForm();
    this.addVehicleError.set(null);
    this.showAddModal.set(true);
  }

  openEditVehicleModal(vehicle: VehicleDto): void {
    const validFuelTypes: CreateVehicleRequest['fuelType'][] = [
      'EV',
      'Diesel',
      'Gasoline',
      'Hybrid',
    ];
    const fuelType = validFuelTypes.includes(vehicle.fuelType as CreateVehicleRequest['fuelType'])
      ? (vehicle.fuelType as CreateVehicleRequest['fuelType'])
      : 'EV';

    this.editingVehicleId.set(vehicle.id);
    this.newVehicleForm = {
      assetCode: vehicle.assetCode,
      name: vehicle.name,
      driverName: vehicle.driverName,
      fuelType,
      routeIndex: null, // Null preserves current Calgary route loop
      status: vehicle.status === 'Alerting' ? 'Idling' : vehicle.status,
      fuelOrBatteryPercent: Math.round(vehicle.fuelOrBatteryPercent),
      odometerKm: vehicle.odometerKm,
    };
    this.addVehicleError.set(null);
    this.showAddModal.set(true);
  }

  closeAddVehicleModal(): void {
    if (this.addingVehicle()) return;
    this.showAddModal.set(false);
    this.editingVehicleId.set(null);
  }

  submitNewVehicle(): void {
    const assetCode = this.newVehicleForm.assetCode.trim().toUpperCase();
    const name = this.newVehicleForm.name.trim();
    const driverName = this.newVehicleForm.driverName.trim();

    if (!assetCode || !name || !driverName) {
      this.addVehicleError.set('Please fill in Asset Code, Vehicle Name, and Driver Name.');
      return;
    }

    this.addingVehicle.set(true);
    this.addVehicleError.set(null);

    const editId = this.editingVehicleId();
    if (editId !== null) {
      const payload: UpdateVehicleRequest = {
        assetCode,
        name,
        driverName,
        fuelType: this.newVehicleForm.fuelType,
        routeIndex: this.newVehicleForm.routeIndex,
        fuelOrBatteryPercent: this.newVehicleForm.fuelOrBatteryPercent,
        odometerKm: this.newVehicleForm.odometerKm,
      };

      this.setVehiclePending(editId, true);
      this.api
        .updateVehicle(editId, payload)
        .pipe(
          finalize(() => {
            this.addingVehicle.set(false);
            this.setVehiclePending(editId, false);
          })
        )
        .subscribe({
          next: (updated) => {
            this.upsertVehicle(updated);
            this.syncVehicleMetadataInAlerts(updated);
            this.showAddModal.set(false);
            this.editingVehicleId.set(null);
          },
          error: (err) => {
            this.addVehicleError.set(
              err?.error?.message ?? 'Failed to update vehicle details.'
            );
          },
        });
      return;
    }

    this.api
      .createVehicle({
        ...this.newVehicleForm,
        assetCode,
        name,
        driverName,
        routeIndex: this.newVehicleForm.routeIndex ?? 0,
      })
      .pipe(finalize(() => this.addingVehicle.set(false)))
      .subscribe({
        next: (created) => {
          this.upsertVehicle(created);
          if (this.statusFilter() && this.statusFilter() !== created.status) {
            this.statusFilter.set('');
          }
          this.showAddModal.set(false);
          this.selectVehicle(created.id);
        },
        error: (err) => {
          this.addVehicleError.set(
            err?.error?.message ?? 'Failed to add vehicle. Please check your inputs.'
          );
        },
      });
  }

  openDecommissionModal(vehicle: VehicleDto): void {
    this.decommissionTarget.set(vehicle);
    this.decommissionError.set(null);
  }

  closeDecommissionModal(): void {
    if (this.decommissioning()) return;
    this.decommissionTarget.set(null);
  }

  onEscapeKey(): void {
    if (this.decommissionTarget()) {
      this.closeDecommissionModal();
      return;
    }

    if (this.showAddModal()) {
      this.closeAddVehicleModal();
    }
  }

  confirmDecommission(): void {
    const target = this.decommissionTarget();
    if (!target) return;

    this.decommissioning.set(true);
    this.decommissionError.set(null);
    this.setVehiclePending(target.id, true);

    this.api
      .deleteVehicle(target.id)
      .pipe(
        finalize(() => {
          this.decommissioning.set(false);
          this.setVehiclePending(target.id, false);
        })
      )
      .subscribe({
        next: () => {
          this.removeVehicleFromState(target.id);
          this.decommissionTarget.set(null);
        },
        error: (err) => {
          this.decommissionError.set(
            err?.error?.message ?? 'Failed to decommission vehicle.'
          );
        },
      });
  }

}
