export type VehicleStatus = 'Moving' | 'Idling' | 'Alerting' | 'Offline';
export type AlertType = 'Speeding' | 'HarshBraking' | 'ExcessiveIdling' | 'EngineDtc';
export type AlertSeverity = 'Info' | 'Warning' | 'Critical';
export type AlertStatus = 'New' | 'Acknowledged' | 'Resolved';
export type SignalRState = 'Connected' | 'Reconnecting' | 'Disconnected';

export interface VehicleDto {
  id: number;
  assetCode: string;
  name: string;
  driverName: string;
  fuelType: string;
  latitude: number;
  longitude: number;
  speedKmh: number;
  headingDegrees: number;
  fuelOrBatteryPercent: number;
  odometerKm: number;
  status: VehicleStatus;
  lastSeenUtc: string;
  activeAlertCount: number;
  safetyScore: number;
}

export interface TelemetryBreadcrumb {
  latitude: number;
  longitude: number;
  speedKmh: number;
  recordedAtUtc: string;
}

export interface AlertDto {
  id: number;
  vehicleId: number;
  vehicleAssetCode: string;
  vehicleName: string;
  type: AlertType;
  severity: AlertSeverity;
  status: AlertStatus;
  diagnosticCode: string | null;
  message: string;
  latitude: number;
  longitude: number;
  createdAtUtc: string;
}

export interface GeofenceZone {
  id: number;
  name: string;
  category: string;
  centerLatitude: number;
  centerLongitude: number;
  radiusMeters: number;
}

export interface DispatchCandidateDto {
  vehicleId: number;
  assetCode: string;
  vehicleName: string;
  driverName: string;
  status: VehicleStatus;
  distanceKm: number;
  estimatedEtaMinutes: number;
  safetyScore: number;
}

export interface AiTriageResultDto {
  vehicleId: number;
  assetCode: string;
  riskLevel: 'Low' | 'Medium' | 'High' | 'Critical' | string;
  rootCauseSummary: string;
  recommendedAction: string;
  draftMessage: string;
  isRuleBasedFallback: boolean;
  sourceEvents: string[];
  generatedAtUtc: string;
}

export interface CreateVehicleRequest {
  assetCode: string;
  name: string;
  driverName: string;
  fuelType: 'EV' | 'Diesel' | 'Gasoline' | 'Hybrid';
  routeIndex: number;
  status: Exclude<VehicleStatus, 'Alerting'>;
  fuelOrBatteryPercent: number;
  odometerKm: number;
}

export interface UpdateVehicleRequest {
  assetCode: string;
  name: string;
  driverName: string;
  fuelType: 'EV' | 'Diesel' | 'Gasoline' | 'Hybrid';
  routeIndex?: number | null;
  fuelOrBatteryPercent?: number;
  odometerKm?: number;
}
