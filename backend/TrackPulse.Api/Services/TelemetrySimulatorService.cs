using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Data;
using TrackPulse.Api.Hubs;
using TrackPulse.Api.Models;

namespace TrackPulse.Api.Services;

public class TelemetrySimulatorService(
    IServiceScopeFactory scopeFactory,
    GeoDispatchService geoService,
    IHubContext<FleetHub> hubContext,
    FleetStateCoordinator stateCoordinator,
    CalgaryRoadRouteProvider roadRouteProvider,
    ILogger<TelemetrySimulatorService> logger) : BackgroundService
{
    private readonly Random _rng = new();
    private readonly HashSet<int> _snappedVehicleIds = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SimulateTickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error occurred during telemetry simulation tick.");
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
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
            
            const int maxConcurrentAlerting = 3;
            int alertingCount = vehicles.Count(x => x.Status == VehicleStatus.Alerting);

            foreach (var v in vehicles)
            {
                if (v.Status != VehicleStatus.Offline)
                {
                    var (road, isRoadSnapped) = await roadRouteProvider.GetRoadCorridorAsync(v.RouteIndex, ct);
                    int count = road.Count;
                    int cycleLen = count > 1 ? 2 * (count - 1) : 1;

                    int currentStep = v.WaypointIndex % cycleLen;
                    int currentTargetIdx = currentStep < count ? currentStep : cycleLen - currentStep;
                    var currentTarget = road[currentTargetIdx];
                    double distToTarget = Math.Sqrt(
                        Math.Pow(currentTarget.Lat - v.Latitude, 2) +
                        Math.Pow(currentTarget.Lon - v.Longitude, 2));

                    // Force-snap each vehicle onto the actual road polyline once OSRM geometry is ready
                    bool needsSnap = (isRoadSnapped && !_snappedVehicleIds.Contains(v.Id)) || distToTarget > 0.0015;
                    if (needsSnap)
                    {
                        int nearestIdx = FindNearestVertexIndex(road, v.Latitude, v.Longitude);
                        v.Latitude = road[nearestIdx].Lat;
                        v.Longitude = road[nearestIdx].Lon;
                        v.WaypointIndex = (nearestIdx + 1) % cycleLen;
                        if (isRoadSnapped)
                        {
                            _snappedVehicleIds.Add(v.Id);
                        }
                    }

                    if (v.Status != VehicleStatus.Idling && count > 1)
                    {
                        v.SpeedKmh = Math.Clamp(v.SpeedKmh + _rng.Next(-5, 7), 40, 105);

                        // Advance along dense road vertices; 3x visual speed multiplier keeps demo movement clearly visible
                        const double tickSeconds = 3.0;
                        const double demoSpeedMultiplier = 3.0;
                        double travelKm = (v.SpeedKmh * (tickSeconds / 3600.0)) * demoSpeedMultiplier;
                        double remainingDeg = travelKm / 111.0;

                        int guard = 0;
                        while (remainingDeg > 1e-6 && guard++ < 60)
                        {
                            int stepIdx = v.WaypointIndex % cycleLen;
                            int actualIdx = stepIdx < count ? stepIdx : cycleLen - stepIdx;
                            var target = road[actualIdx];

                            double dLat = target.Lat - v.Latitude;
                            double dLon = target.Lon - v.Longitude;
                            double segDist = Math.Sqrt(dLat * dLat + dLon * dLon);

                            if (segDist < 1e-7)
                            {
                                v.WaypointIndex = (v.WaypointIndex + 1) % cycleLen;
                                continue;
                            }

                            // Adjust longitude delta by cos(latitude) for accurate heading at Calgary (~51 deg N)
                            double cosLat = Math.Cos(v.Latitude * Math.PI / 180.0);
                            v.HeadingDegrees = Math.Round((Math.Atan2(dLon * cosLat, dLat) * 180 / Math.PI + 360) % 360, 1);

                            if (segDist <= remainingDeg)
                            {
                                v.Latitude = target.Lat;
                                v.Longitude = target.Lon;
                                remainingDeg -= segDist;
                                v.WaypointIndex = (v.WaypointIndex + 1) % cycleLen;
                            }
                            else
                            {
                                double ratio = remainingDeg / segDist;
                                v.Latitude += dLat * ratio;
                                v.Longitude += dLon * ratio;
                                remainingDeg = 0;
                            }
                        }

                        v.OdometerKm += 1;
                        v.FuelOrBatteryPercent = Math.Max(12, Math.Round(v.FuelOrBatteryPercent - 0.08, 1));
                    }

                    // Respect recent manual status changes before random Moving <-> Idling flips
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

                    if (v.Status != VehicleStatus.Alerting && _rng.Next(1000) < 3)
                    {
                        var alert = GenerateRandomAlert(v, now);

                        // Cap simultaneous Alerting vehicles so the fleet never saturates to 100% Alerting
                        bool exceedsCriticalCap =
                            alert.Severity == AlertSeverity.Critical &&
                            alertingCount >= maxConcurrentAlerting;

                        if (!exceedsCriticalCap)
                        {
                            db.Alerts.Add(alert);
                            v.Alerts.Add(alert);
                            if (alert.Severity == AlertSeverity.Critical)
                            {
                                v.Status = VehicleStatus.Alerting;
                                alertingCount++;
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
                }

                // Always include every vehicle (including Offline) in the live snapshot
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
    
    private static int FindNearestVertexIndex(
        IReadOnlyList<RoadPoint> road,
        double lat,
        double lon)
    {
        int bestIdx = 0;
        double bestDistSq = double.MaxValue;

        for (int i = 0; i < road.Count; i++)
        {
            double dLat = road[i].Lat - lat;
            double dLon = road[i].Lon - lon;
            double distSq = dLat * dLat + dLon * dLon;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestIdx = i;
            }
        }

        return bestIdx;
    }
}
