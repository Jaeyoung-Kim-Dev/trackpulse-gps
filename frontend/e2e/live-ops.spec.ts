import { expect, test } from '@playwright/test';

const mockVehicles = [
  {
    id: 1,
    assetCode: 'CGY-EV-101',
    name: 'Ford E-Transit',
    driverName: 'Sarah Chen',
    fuelType: 'EV',
    latitude: 51.0486,
    longitude: -114.0708,
    speedKmh: 64,
    headingDegrees: 90,
    fuelOrBatteryPercent: 85,
    odometerKm: 18420,
    status: 'Moving',
    lastSeenUtc: new Date().toISOString(),
    activeAlertCount: 0,
    safetyScore: 96,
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

test.beforeEach(async ({ page }) => {
  // Stub backend REST endpoints for deterministic CI execution
  await page.route('**/api/fleet/vehicles', (route) =>
    route.fulfill({ json: mockVehicles })
  );
  await page.route('**/api/fleet/alerts*', (route) =>
    route.fulfill({ json: [] })
  );
  await page.route('**/api/fleet/geofences', (route) =>
    route.fulfill({ json: [] })
  );
  await page.route('**/api/fleet/vehicles/*/breadcrumbs*', (route) =>
    route.fulfill({ json: [] })
  );
  await page.route('**/api/fleet/vehicles/2/resolve-alerts', (route) =>
    route.fulfill({
      json: { ...mockVehicles[1], status: 'Idling', activeAlertCount: 0 },
    })
  );
  await page.route('**/api/fleet/dispatch/nearest*', (route) =>
    route.fulfill({
      json: [
        {
          vehicleId: 1,
          assetCode: 'CGY-EV-101',
          vehicleName: 'Ford E-Transit',
          driverName: 'Sarah Chen',
          status: 'Moving',
          distanceKm: 1.4,
          estimatedEtaMinutes: 3,
          safetyScore: 96,
        },
      ],
    })
  );
});

test('KPI chips sync with sidebar filter and Alerting lock unlocks after Resolve All Alerts', async ({ page }) => {
  await page.goto('/');

  // 1. Click Alerting KPI chip -> sidebar dropdown and list should sync
  await page.getByRole('button', { name: /Alerting: 1/i }).click();
  await expect(page.getByLabel('Filter vehicles by status')).toHaveValue('Alerting');
  await expect(page.getByRole('button', { name: /CGY-SVC-204/i })).toBeVisible();
  await expect(page.getByRole('button', { name: /CGY-EV-101/i })).toHaveCount(0);

  // 2. Select Alerting vehicle -> status dropdown must be locked until resolved
  await page.getByRole('button', { name: /CGY-SVC-204/i }).click();
  const statusSelect = page.getByLabel('Change vehicle status');
  await expect(statusSelect).toBeDisabled();

  // 3. Resolve All Alerts -> vehicle transitions safely to Idling and dropdown unlocks
  await page.getByRole('button', { name: /Resolve All Alerts/i }).click();
  await expect(statusSelect).toBeEnabled();
  await expect(statusSelect).toHaveValue('Idling');
});

test('Nearest Dispatch ranks eligible Calgary vehicles', async ({ page }) => {
  await page.goto('/');

  await page.getByRole('tab', { name: /Nearest Dispatch/i }).click();
  await page.getByRole('button', { name: /Test Downtown Calgary Dispatch/i }).click();

  await expect(page.getByText(/1\.4 km \(~3 min\)/i)).toBeVisible();
  await expect(page.getByText(/CGY-EV-101/i).first()).toBeVisible();
});
