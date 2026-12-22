using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Data;
using TrackPulse.Api.Hubs;
using TrackPulse.Api.Models;

namespace TrackPulse.Api.Services;

public class TelemetrySimulatorService(
    IServiceScopeFactory scopeFactory,
    IHubContext<FleetHub> hubContext,
    GeoDispatchService geoService,
    FleetStateCoordinator stateCoordinator,
    ILogger<TelemetrySimulatorService> logger) : BackgroundService
{
    private readonly Random _rng = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Wait briefly for initial DB migration and seeding to complete
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SimulateTickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Error during telemetry simulation tick.");
            }
        }
    }

        private async Task SimulateTickAsync(CancellationToken ct)
    {
        await stateCoordinator.Lock.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TrackPulseDbContext>();

            var vehicles = await db.Vehicles
                .Include(v => v.Alerts)
                .OrderBy(v => v.AssetCode)
                .ToListAsync(ct);

            if (vehicles.Count == 0)
                return;

            var now = DateTime.UtcNow;
            var updatedDtos = new List<VehicleDto>();
            var createdAlerts = new List<AlertDto>();

            foreach (var v in vehicles)
            {
                if (v.Status != VehicleStatus.Offline)
                {
                    var corridor = CalgaryRoutes.Corridors[v.RouteIndex % CalgaryRoutes.Corridors.Length];
                    var target = corridor[v.WaypointIndex % corridor.Length];

                    double dLat = target.Lat - v.Latitude;
                    double dLon = target.Lon - v.Longitude;
                    double dist = Math.Sqrt(dLat * dLat + dLon * dLon);

                    if (dist < 0.004)
                    {
                        v.WaypointIndex = (v.WaypointIndex + 1) % corridor.Length;
                    }
                    else if (v.Status != VehicleStatus.Idling)
                    {
                        double step = 0.0022;
                        v.Latitude += (dLat / dist) * step;
                        v.Longitude += (dLon / dist) * step;
                        v.HeadingDegrees = Math.Round((Math.Atan2(dLon, dLat) * 180 / Math.PI + 360) % 360, 1);
                        v.SpeedKmh = Math.Clamp(v.SpeedKmh + _rng.Next(-6, 8), 35, 114);
                        v.OdometerKm += 1;
                        v.FuelOrBatteryPercent = Math.Max(12, Math.Round(v.FuelOrBatteryPercent - 0.08, 1));
                    }

                    // Respect recent manual status changes for 30 seconds before random Moving <-> Idling flips
                    if (!stateCoordinator.IsManualOverrideActive(v.Id) && _rng.Next(100) < 4)
                    {
                        bool hasUnresolvedCritical = v.Alerts.Any(a =>
                            a.Status != AlertStatus.Resolved && a.Severity == AlertSeverity.Critical);
                        if (!hasUnresolvedCritical)
                        {
                            v.Status = v.Status == VehicleStatus.Idling ? VehicleStatus.Moving : VehicleStatus.Idling;
                            v.SpeedKmh = v.Status == VehicleStatus.Idling ? 0 : _rng.Next(45, 78);
                        }
                    }

                    v.LastSeenUtc = now;

                    db.TelemetryPoints.Add(new TelemetryPoint
                    {
                        VehicleId = v.Id,
                        Latitude = v.Latitude,
                        Longitude = v.Longitude,
                        SpeedKmh = v.SpeedKmh,
                        HeadingDegrees = v.HeadingDegrees,
                        RecordedAtUtc = now
                    });

                    if (_rng.Next(1000) < 12)
                    {
                        var alert = GenerateRandomAlert(v, now);
                        db.Alerts.Add(alert);
                        v.Alerts.Add(alert);
                        if (alert.Severity == AlertSeverity.Critical)
                        {
                            v.Status = VehicleStatus.Alerting;
                        }

                        await db.SaveChangesAsync(ct);

                        createdAlerts.Add(new AlertDto(
                            alert.Id, v.Id, v.AssetCode, v.Name,
                            alert.Type, alert.Severity, alert.Status,
                            alert.DiagnosticCode, alert.Message,
                            alert.Latitude, alert.Longitude, alert.CreatedAtUtc
                        ));
                    }
                }

                int activeAlerts = v.Alerts.Count(a => a.Status != AlertStatus.Resolved);
                updatedDtos.Add(new VehicleDto(
                    v.Id, v.AssetCode, v.Name, v.DriverName, v.FuelType,
                    Math.Round(v.Latitude, 5), Math.Round(v.Longitude, 5),
                    Math.Round(v.SpeedKmh, 1), v.HeadingDegrees,
                    v.FuelOrBatteryPercent, v.OdometerKm,
                    v.Status, v.LastSeenUtc,
                    activeAlerts,
                    geoService.CalculateDriverSafetyScore(v.Alerts)
                ));
            }

            await db.SaveChangesAsync(ct);

            await hubContext.Clients.All.SendAsync("FleetTelemetryBatch", updatedDtos, ct);

            foreach (var alertDto in createdAlerts)
            {
                await hubContext.Clients.All.SendAsync("AlertCreated", alertDto, ct);
            }
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }



    private FleetAlert GenerateRandomAlert(Vehicle v, DateTime now)
    {
        int roll = _rng.Next(100);
        if (roll < 35)
        {
            return new FleetAlert
            {
                VehicleId = v.Id,
                Type = AlertType.Speeding,
                Severity = AlertSeverity.Warning,
                Status = AlertStatus.New,
                Message = $"Speeding detected ({Math.Max(108, (int)v.SpeedKmh)} km/h) along Calgary corridor.",
                Latitude = v.Latitude,
                Longitude = v.Longitude,
                CreatedAtUtc = now
            };
        }

        if (roll < 65)
        {
            return new FleetAlert
            {
                VehicleId = v.Id,
                Type = AlertType.HarshBraking,
                Severity = AlertSeverity.Warning,
                Status = AlertStatus.New,
                Message = "Harsh braking event (-0.52g deceleration) recorded.",
                Latitude = v.Latitude,
                Longitude = v.Longitude,
                CreatedAtUtc = now
            };
        }

        if (roll < 85)
        {
            return new FleetAlert
            {
                VehicleId = v.Id,
                Type = AlertType.ExcessiveIdling,
                Severity = AlertSeverity.Info,
                Status = AlertStatus.New,
                Message = "Extended idling (> 15 min) detected with engine running.",
                Latitude = v.Latitude,
                Longitude = v.Longitude,
                CreatedAtUtc = now
            };
        }

        string dtc = v.FuelType == "EV" ? "EV-BATT-TEMP" : "P0300";
        string dtcDesc = v.FuelType == "EV"
            ? "High-voltage battery cooling loop warning."
            : "OBD-II random/multiple cylinder misfire detected.";

        return new FleetAlert
        {
            VehicleId = v.Id,
            Type = AlertType.EngineDtc,
            Severity = AlertSeverity.Critical,
            Status = AlertStatus.New,
            DiagnosticCode = dtc,
            Message = dtcDesc,
            Latitude = v.Latitude,
            Longitude = v.Longitude,
            CreatedAtUtc = now
        };
    }
}
