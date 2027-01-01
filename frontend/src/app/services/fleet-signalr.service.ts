import { Injectable, signal } from '@angular/core';
import * as signalR from '@microsoft/signalr';
import { Subject } from 'rxjs';
import { APP_SETTINGS } from '../config/app-settings';
import { AlertDto, SignalRState, VehicleDto } from '../models/fleet.models';

@Injectable({ providedIn: 'root' })
export class FleetSignalRService {
  private connection: signalR.HubConnection | null = null;

  readonly connectionState = signal<SignalRState>('Disconnected');
  readonly telemetryBatch$ = new Subject<VehicleDto[]>();
  readonly alertCreated$ = new Subject<AlertDto>();
  readonly alertUpdated$ = new Subject<AlertDto>();
  readonly alertsBatchUpdated$ = new Subject<AlertDto[]>();
  readonly vehicleCreated$ = new Subject<VehicleDto>();
  readonly vehicleUpdated$ = new Subject<VehicleDto>();
  readonly vehicleDeleted$ = new Subject<number>();
  readonly reconnected$ = new Subject<void>();

  start(): void {
    if (this.connection) return;

    this.connection = new signalR.HubConnectionBuilder()
      .withUrl(APP_SETTINGS.signalRHubUrl)
      .withAutomaticReconnect([0, 2000, 5000, 10000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    this.connection.on('FleetTelemetryBatch', (batch: VehicleDto[]) => {
      this.telemetryBatch$.next(batch);
    });

    this.connection.on('AlertCreated', (alert: AlertDto) => {
      this.alertCreated$.next(alert);
    });

    this.connection.on('AlertUpdated', (alert: AlertDto) => {
      this.alertUpdated$.next(alert);
    });

    this.connection.on('AlertsBatchUpdated', (alerts: AlertDto[]) => {
      this.alertsBatchUpdated$.next(alerts);
    });

    this.connection.on('VehicleCreated', (vehicle: VehicleDto) => {
      this.vehicleCreated$.next(vehicle);
    });

    this.connection.on('VehicleUpdated', (vehicle: VehicleDto) => {
      this.vehicleUpdated$.next(vehicle);
    });

    this.connection.on('VehicleDeleted', (vehicleId: number) => {
      this.vehicleDeleted$.next(vehicleId);
    });

    this.connection.onreconnecting(() => {
      this.connectionState.set('Reconnecting');
    });

    this.connection.onreconnected(() => {
      this.connectionState.set('Connected');
      // Notify subscribers to re-fetch full REST snapshot so no alerts were missed
      this.reconnected$.next();
    });

    this.connection.onclose(() => {
      this.connectionState.set('Disconnected');
    });

    this.connectionState.set('Reconnecting');
    this.connection
      .start()
      .then(() => this.connectionState.set('Connected'))
      .catch(() => this.connectionState.set('Disconnected'));
  }

  stop(): void {
    if (!this.connection) return;
    this.connection.stop();
    this.connection = null;
    this.connectionState.set('Disconnected');
  }
}
