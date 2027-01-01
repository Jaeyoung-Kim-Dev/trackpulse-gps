import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { APP_SETTINGS } from '../config/app-settings';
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
} from '../models/fleet.models';

@Injectable({ providedIn: 'root' })
export class FleetApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = APP_SETTINGS.apiBaseUrl;

  getVehicles(status?: VehicleStatus | '', search?: string): Observable<VehicleDto[]> {
    let params = new HttpParams();
    if (status) params = params.set('status', status);
    if (search?.trim()) params = params.set('search', search.trim());
    return this.http.get<VehicleDto[]>(`${this.baseUrl}/vehicles`, { params });
  }

  createVehicle(payload: CreateVehicleRequest): Observable<VehicleDto> {
    return this.http.post<VehicleDto>(`${this.baseUrl}/vehicles`, payload);
  }

  updateVehicle(vehicleId: number, payload: UpdateVehicleRequest): Observable<VehicleDto> {
    return this.http.put<VehicleDto>(`${this.baseUrl}/vehicles/${vehicleId}`, payload);
  }

  deleteVehicle(vehicleId: number): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/vehicles/${vehicleId}`);
  }

  getBreadcrumbs(vehicleId: number, limit = 200): Observable<TelemetryBreadcrumb[]> {
    return this.http.get<TelemetryBreadcrumb[]>(
      `${this.baseUrl}/vehicles/${vehicleId}/breadcrumbs`,
      { params: { limit } }
    );
  }

  getAlerts(status?: AlertStatus | '', severity?: AlertSeverity | ''): Observable<AlertDto[]> {
    let params = new HttpParams();
    if (status) params = params.set('status', status);
    if (severity) params = params.set('severity', severity);
    return this.http.get<AlertDto[]>(`${this.baseUrl}/alerts`, { params });
  }

  updateAlertStatus(alertId: number, status: AlertStatus): Observable<AlertDto> {
    return this.http.patch<AlertDto>(`${this.baseUrl}/alerts/${alertId}/status`, { status });
  }

  getGeofences(): Observable<GeofenceZone[]> {
    return this.http.get<GeofenceZone[]>(`${this.baseUrl}/geofences`);
  }

  getNearestDispatch(lat: number, lon: number): Observable<DispatchCandidateDto[]> {
    const params = new HttpParams().set('lat', lat).set('lon', lon);
    return this.http.get<DispatchCandidateDto[]>(`${this.baseUrl}/dispatch/nearest`, { params });
  }

  runAiTriage(vehicleId: number): Observable<AiTriageResultDto> {
    return this.http.post<AiTriageResultDto>(
      `${this.baseUrl}/vehicles/${vehicleId}/ai-triage`,
      {}
    );
  }

  updateVehicleStatus(vehicleId: number, status: VehicleStatus): Observable<VehicleDto> {
    return this.http.patch<VehicleDto>(`${this.baseUrl}/vehicles/${vehicleId}/status`, { status });
  }

  resolveAllVehicleAlerts(vehicleId: number): Observable<VehicleDto> {
    return this.http.post<VehicleDto>(
      `${this.baseUrl}/vehicles/${vehicleId}/resolve-alerts`,
      {}
    );
  }
}
