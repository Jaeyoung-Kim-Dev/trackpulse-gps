import { Component, input, output, provideZonelessChangeDetection, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, Subject } from 'rxjs';
import { FleetMapComponent } from '../../components/fleet-map/fleet-map.component';
import { AlertDto, VehicleDto } from '../../models/fleet.models';
import { FleetApiService } from '../../services/fleet-api.service';
import { FleetSignalRService } from '../../services/fleet-signalr.service';
import { LiveOpsComponent } from './live-ops.component';

// Lightweight stub to avoid loading ArcGIS WebGL map tiles during headless unit tests
@Component({
  selector: 'app-fleet-map',
  standalone: true,
  template: '<div data-testid="mock-fleet-map"></div>',
})
class MockFleetMapComponent {
  vehicles = input<VehicleDto[]>([]);
  geofences = input<unknown[]>([]);
  breadcrumbs = input<unknown[]>([]);
  selectedVehicleId = input<number | null>(null);
  dispatchMode = input<boolean>(false);
  dispatchTarget = input<{ lat: number; lon: number } | null>(null);
  vehicleSelected = output<number>();
  dispatchPointPicked = output<{ lat: number; lon: number }>();
}

describe('LiveOpsComponent', () => {
  let fixture: ComponentFixture<LiveOpsComponent>;
  let component: LiveOpsComponent;

  const telemetryBatch$ = new Subject<VehicleDto[]>();
  const alertCreated$ = new Subject<AlertDto>();
  const alertUpdated$ = new Subject<AlertDto>();
  const alertsBatchUpdated$ = new Subject<AlertDto[]>();
  const vehicleCreated$ = new Subject<VehicleDto>();
  const vehicleUpdated$ = new Subject<VehicleDto>();
  const vehicleDeleted$ = new Subject<number>();
  const reconnected$ = new Subject<void>();

  const sampleVehicles: VehicleDto[] = [
    {
      id: 1,
      assetCode: 'CGY-EV-101',
      name: 'Ford E-Transit',
      driverName: 'Sarah Chen',
      fuelType: 'EV',
      latitude: 51.0486,
      longitude: -114.0708,
      speedKmh: 62,
      headingDegrees: 90,
      fuelOrBatteryPercent: 84,
      odometerKm: 18420,
      status: 'Moving',
      lastSeenUtc: new Date().toISOString(),
      activeAlertCount: 0,
      safetyScore: 95,
    },
    {
      id: 2,
      assetCode: 'CGY-SVC-204',
      name: 'RAM ProMaster',
      driverName: 'Marcus Reid',
      fuelType: 'Diesel',
      latitude: 51.06,
      longitude: -114.08,
      speedKmh: 0,
      headingDegrees: 0,
      fuelOrBatteryPercent: 60,
      odometerKm: 52100,
      status: 'Alerting',
      lastSeenUtc: new Date().toISOString(),
      activeAlertCount: 1,
      safetyScore: 72,
    },
  ];

  const apiSpy = jasmine.createSpyObj<FleetApiService>('FleetApiService', [
    'createVehicle',
    'deleteVehicle',
    'getVehicles',
    'getAlerts',
    'getGeofences',
    'getBreadcrumbs',
    'getNearestDispatch',
    'updateAlertStatus',
    'resolveAllVehicleAlerts',
    'updateVehicle',
    'updateVehicleStatus',
    'runAiTriage',
  ]);

  const signalRMock = {
    connectionState: signal<'Connected' | 'Reconnecting' | 'Disconnected'>('Connected'),
    telemetryBatch$,
    alertCreated$,
    alertUpdated$,
    alertsBatchUpdated$,
    vehicleCreated$,
    vehicleDeleted$,
    vehicleUpdated$,
    reconnected$,
    start: jasmine.createSpy('start'),
    stop: jasmine.createSpy('stop'),
  };

  beforeEach(async () => {
    apiSpy.createVehicle.calls.reset();
    apiSpy.getVehicles.and.returnValue(of(sampleVehicles));
    apiSpy.getAlerts.and.returnValue(of([]));
    apiSpy.getGeofences.and.returnValue(of([]));
    apiSpy.getBreadcrumbs.and.returnValue(of([]));

    await TestBed.configureTestingModule({
      imports: [LiveOpsComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: FleetApiService, useValue: apiSpy },
        { provide: FleetSignalRService, useValue: signalRMock },
      ],
    })
      .overrideComponent(LiveOpsComponent, {
        remove: { imports: [FleetMapComponent] },
        add: { imports: [MockFleetMapComponent] },
      })
      .compileComponents();

    fixture = TestBed.createComponent(LiveOpsComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('syncs KPI filter chips with sidebar dropdown and filters vehicles', () => {
    component.filterByStatus('Alerting');
    expect(component.statusFilter()).toBe('Alerting');
    expect(component.filteredVehicles().length).toBe(1);
    expect(component.filteredVehicles()[0].assetCode).toBe('CGY-SVC-204');

    // Clicking the active status chip toggles back to All
    component.filterByStatus('Alerting');
    expect(component.statusFilter()).toBe('');
    expect(component.filteredVehicles().length).toBe(2);
  });

  it('ignores stale telemetryBatch ticks for vehicles with in-flight mutations', () => {
    const mutateResponse$ = new Subject<VehicleDto>();
    apiSpy.updateVehicleStatus.and.returnValue(mutateResponse$);

    // Start manual status change on vehicle #1
    component.changeVehicleStatus(1, 'Offline');
    expect(component.isVehiclePending(1)).toBeTrue();

    // Simulate a stale simulator tick arriving before the HTTP mutation completes
    const staleBatch = sampleVehicles.map((v) =>
      v.id === 1 ? { ...v, status: 'Idling' as const } : v
    );
    telemetryBatch$.next(staleBatch);

    // Vehicle #1 should keep its pre-batch state until the HTTP mutation settles
    expect(component.vehicles().find((v) => v.id === 1)?.status).toBe('Moving');

    mutateResponse$.next({ ...sampleVehicles[0], status: 'Offline', speedKmh: 0 });
    mutateResponse$.complete();

    expect(component.isVehiclePending(1)).toBeFalse();
    expect(component.vehicles().find((v) => v.id === 1)?.status).toBe('Offline');
  });

  it('adds a new fleet vehicle, closes the modal, and selects it', () => {
    const createdVehicle: VehicleDto = {
      id: 3,
      assetCode: 'CGY-EV-305',
      name: 'Ford E-Transit Cargo',
      driverName: 'Alex Kim',
      fuelType: 'EV',
      latitude: 51.05,
      longitude: -114.07,
      speedKmh: 55,
      headingDegrees: 0,
      fuelOrBatteryPercent: 95,
      odometerKm: 1200,
      status: 'Moving',
      lastSeenUtc: new Date().toISOString(),
      activeAlertCount: 0,
      safetyScore: 100,
    };

    apiSpy.createVehicle.and.returnValue(of(createdVehicle));

    component.openAddVehicleModal();
    component.newVehicleForm = {
      assetCode: 'cgy-ev-305',
      name: 'Ford E-Transit Cargo',
      driverName: 'Alex Kim',
      fuelType: 'EV',
      routeIndex: 1,
      status: 'Moving',
      fuelOrBatteryPercent: 95,
      odometerKm: 1200,
    };

    component.submitNewVehicle();

    expect(apiSpy.createVehicle).toHaveBeenCalledWith(
      jasmine.objectContaining({ assetCode: 'CGY-EV-305' })
    );
    expect(component.showAddModal()).toBeFalse();
    expect(component.selectedVehicleId()).toBe(3);
    expect(component.vehicles().some((v) => v.id === 3)).toBeTrue();
  });

  it('upserts vehicles broadcast via SignalR VehicleCreated without duplicates', () => {
    const broadcastVehicle: VehicleDto = {
      ...sampleVehicles[0],
      id: 4,
      assetCode: 'CGY-HYB-401',
    };

    vehicleCreated$.next(broadcastVehicle);
    vehicleCreated$.next(broadcastVehicle);

    const matches = component.vehicles().filter((v) => v.id === 4);
    expect(matches.length).toBe(1);
  });

  it('edits an existing vehicle and updates its driver and model', () => {
    const updatedVehicle: VehicleDto = {
      ...sampleVehicles[0],
      name: 'Ford E-Transit Extended',
      driverName: 'Jordan Park',
    };
    apiSpy.updateVehicle.and.returnValue(of(updatedVehicle));

    component.openEditVehicleModal(sampleVehicles[0]);
    component.newVehicleForm.name = 'Ford E-Transit Extended';
    component.newVehicleForm.driverName = 'Jordan Park';
    component.submitNewVehicle();

    expect(apiSpy.updateVehicle).toHaveBeenCalledWith(
      1,
      jasmine.objectContaining({
        name: 'Ford E-Transit Extended',
        driverName: 'Jordan Park',
      })
    );
    expect(component.showAddModal()).toBeFalse();
    expect(component.vehicles().find((v) => v.id === 1)?.driverName).toBe('Jordan Park');
  });

  it('decommissions a vehicle, closes its drawer, and removes it from the list', () => {
    apiSpy.deleteVehicle.and.returnValue(of(void 0));

    component.selectVehicle(1);
    component.openDecommissionModal(sampleVehicles[0]);
    component.confirmDecommission();

    expect(apiSpy.deleteVehicle).toHaveBeenCalledWith(1);
    expect(component.decommissionTarget()).toBeNull();
    expect(component.selectedVehicleId()).toBeNull();
    expect(component.vehicles().some((v) => v.id === 1)).toBeFalse();
  });

  it('closes Add/Edit and Decommission modals when pressing Escape', () => {
    component.openAddVehicleModal();
    expect(component.showAddModal()).toBeTrue();

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    expect(component.showAddModal()).toBeFalse();

    component.openDecommissionModal(sampleVehicles[0]);
    expect(component.decommissionTarget()).not.toBeNull();

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    expect(component.decommissionTarget()).toBeNull();
  });
});
