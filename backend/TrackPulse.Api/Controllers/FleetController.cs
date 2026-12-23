using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Data;
using TrackPulse.Api.Hubs;
using TrackPulse.Api.Models;
using TrackPulse.Api.Services;

namespace TrackPulse.Api.Controllers;

[ApiController]
[Route("api/fleet")]
public class FleetController(
    TrackPulseDbContext db,
    GeoDispatchService geoService,
    IFleetAiTriageService aiTriageService,
    IHubContext<FleetHub> hubContext,
    FleetStateCoordinator stateCoordinator) : ControllerBase
{
    [HttpGet("vehicles")]
    public async Task<ActionResult<List<VehicleDto>>> GetVehicles(
        [FromQuery] VehicleStatus? status,
        [FromQuery] string? search)
    {
        var query = db.Vehicles.Include(v => v.Alerts).AsNoTracking().AsQueryable();

        if (status.HasValue)
            query = query.Where(v => v.Status == status.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(v =>
                v.AssetCode.ToLower().Contains(term) ||
                v.Name.ToLower().Contains(term) ||
                v.DriverName.ToLower().Contains(term));
        }

        var vehicles = await query.OrderBy(v => v.AssetCode).ToListAsync();

        var result = vehicles.Select(v => new VehicleDto(
            v.Id, v.AssetCode, v.Name, v.DriverName, v.FuelType,
            Math.Round(v.Latitude, 5), Math.Round(v.Longitude, 5),
            Math.Round(v.SpeedKmh, 1), v.HeadingDegrees,
            v.FuelOrBatteryPercent, v.OdometerKm,
            v.Status, v.LastSeenUtc,
            v.Alerts.Count(a => a.Status != AlertStatus.Resolved),
            geoService.CalculateDriverSafetyScore(v.Alerts)
        )).ToList();

        return Ok(result);
    }

    [HttpGet("vehicles/{id:int}/breadcrumbs")]
    public async Task<ActionResult> GetBreadcrumbs(int id, [FromQuery] int limit = 200)
    {
        var points = await db.TelemetryPoints
            .AsNoTracking()
            .Where(t => t.VehicleId == id)
            .OrderByDescending(t => t.RecordedAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .OrderBy(t => t.RecordedAtUtc)
            .Select(t => new { t.Latitude, t.Longitude, t.SpeedKmh, t.RecordedAtUtc })
            .ToListAsync();

        return Ok(points);
    }

    [HttpGet("alerts")]
    public async Task<ActionResult<List<AlertDto>>> GetAlerts(
        [FromQuery] AlertStatus? status,
        [FromQuery] AlertSeverity? severity)
    {
        var query = db.Alerts
            .Include(a => a.Vehicle)
            .AsNoTracking()
            .AsQueryable();

        if (status.HasValue)
            query = query.Where(a => a.Status == status.Value);

        if (severity.HasValue)
            query = query.Where(a => a.Severity == severity.Value);

        var alerts = await query
            .OrderBy(a => a.Status == AlertStatus.Resolved ? 1 : 0)
            .ThenByDescending(a => a.CreatedAtUtc)
            .Take(60)
            .Select(a => new AlertDto(
                a.Id, a.VehicleId,
                a.Vehicle != null ? a.Vehicle.AssetCode : "UNKNOWN",
                a.Vehicle != null ? a.Vehicle.Name : "",
                a.Type, a.Severity, a.Status,
                a.DiagnosticCode, a.Message,
                a.Latitude, a.Longitude, a.CreatedAtUtc
            ))
            .ToListAsync();

        return Ok(alerts);
    }

    [HttpPatch("alerts/{id:int}/status")]
    public async Task<ActionResult<AlertDto>> UpdateAlertStatus(int id, [FromBody] UpdateAlertStatusRequest request)
    {
        await stateCoordinator.Lock.WaitAsync();
        try
        {
            var alert = await db.Alerts.Include(a => a.Vehicle).FirstOrDefaultAsync(a => a.Id == id);
            if (alert is null)
                return NotFound(new { message = "Alert not found." });

            alert.Status = request.Status;
            alert.UpdatedAtUtc = DateTime.UtcNow;

            if (request.Status == AlertStatus.Resolved &&
                alert.Vehicle is not null &&
                alert.Vehicle.Status == VehicleStatus.Alerting)
            {
                bool stillHasCritical = await db.Alerts.AnyAsync(a =>
                    a.VehicleId == alert.VehicleId &&
                    a.Id != alert.Id &&
                    a.Status != AlertStatus.Resolved &&
                    a.Severity == AlertSeverity.Critical);

                if (!stillHasCritical)
                {
                    alert.Vehicle.Status = VehicleStatus.Idling;
                    alert.Vehicle.SpeedKmh = 0;
                    stateCoordinator.MarkManualOverride(alert.Vehicle.Id, TimeSpan.FromSeconds(15));
                }
            }

            await db.SaveChangesAsync();

            var alertDto = new AlertDto(
                alert.Id, alert.VehicleId,
                alert.Vehicle?.AssetCode ?? "UNKNOWN",
                alert.Vehicle?.Name ?? "",
                alert.Type, alert.Severity, alert.Status,
                alert.DiagnosticCode, alert.Message,
                alert.Latitude, alert.Longitude, alert.CreatedAtUtc
            );

            await hubContext.Clients.All.SendAsync("AlertUpdated", alertDto);

            if (alert.Vehicle is not null)
            {
                var vehicleAlerts = await db.Alerts
                    .AsNoTracking()
                    .Where(a => a.VehicleId == alert.VehicleId)
                    .ToListAsync();

                var vehicleDto = new VehicleDto(
                    alert.Vehicle.Id, alert.Vehicle.AssetCode, alert.Vehicle.Name,
                    alert.Vehicle.DriverName, alert.Vehicle.FuelType,
                    Math.Round(alert.Vehicle.Latitude, 5), Math.Round(alert.Vehicle.Longitude, 5),
                    Math.Round(alert.Vehicle.SpeedKmh, 1), alert.Vehicle.HeadingDegrees,
                    alert.Vehicle.FuelOrBatteryPercent, alert.Vehicle.OdometerKm,
                    alert.Vehicle.Status, alert.Vehicle.LastSeenUtc,
                    vehicleAlerts.Count(a => a.Status != AlertStatus.Resolved),
                    geoService.CalculateDriverSafetyScore(vehicleAlerts)
                );

                await hubContext.Clients.All.SendAsync("VehicleUpdated", vehicleDto);
            }

            return Ok(alertDto);
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }

    [HttpPost("vehicles/{id:int}/resolve-alerts")]
    public async Task<ActionResult<VehicleDto>> ResolveAllVehicleAlerts(int id)
    {
        await stateCoordinator.Lock.WaitAsync();
        try
        {
            var vehicle = await db.Vehicles.Include(v => v.Alerts).FirstOrDefaultAsync(v => v.Id == id);
            if (vehicle is null)
                return NotFound(new { message = "Vehicle not found." });

            var now = DateTime.UtcNow;
            var openAlerts = vehicle.Alerts.Where(a => a.Status != AlertStatus.Resolved).ToList();
            foreach (var alert in openAlerts)
            {
                alert.Status = AlertStatus.Resolved;
                alert.UpdatedAtUtc = now;
            }

            if (vehicle.Status == VehicleStatus.Alerting)
            {
                vehicle.Status = VehicleStatus.Idling;
                vehicle.SpeedKmh = 0;
                stateCoordinator.MarkManualOverride(vehicle.Id, TimeSpan.FromSeconds(15));
            }

            await db.SaveChangesAsync();

            var alertDtos = openAlerts.Select(alert => new AlertDto(
                alert.Id, vehicle.Id, vehicle.AssetCode, vehicle.Name,
                alert.Type, alert.Severity, alert.Status,
                alert.DiagnosticCode, alert.Message,
                alert.Latitude, alert.Longitude, alert.CreatedAtUtc
            )).ToList();

            var vehicleDto = new VehicleDto(
                vehicle.Id, vehicle.AssetCode, vehicle.Name, vehicle.DriverName, vehicle.FuelType,
                Math.Round(vehicle.Latitude, 5), Math.Round(vehicle.Longitude, 5),
                Math.Round(vehicle.SpeedKmh, 1), vehicle.HeadingDegrees,
                vehicle.FuelOrBatteryPercent, vehicle.OdometerKm,
                vehicle.Status, vehicle.LastSeenUtc,
                0,
                geoService.CalculateDriverSafetyScore(vehicle.Alerts)
            );

            // Send alerts as a single batch before vehicle status update to avoid out-of-order lag
            if (alertDtos.Count > 0)
            {
                await hubContext.Clients.All.SendAsync("AlertsBatchUpdated", alertDtos);
            }
            await hubContext.Clients.All.SendAsync("VehicleUpdated", vehicleDto);

            return Ok(vehicleDto);
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }
    
    [HttpGet("geofences")]
    public async Task<ActionResult<List<GeofenceZone>>> GetGeofences()
    {
        return Ok(await db.GeofenceZones.AsNoTracking().ToListAsync());
    }

    [HttpGet("dispatch/nearest")]
    public async Task<ActionResult<List<DispatchCandidateDto>>> GetNearestDispatchCandidates(
        [FromQuery] double lat = 51.0486,
        [FromQuery] double lon = -114.0708)
    {
        var vehicles = await db.Vehicles.Include(v => v.Alerts).AsNoTracking().ToListAsync();
        var ranked = geoService.RankEligibleVehiclesForDispatch(vehicles, lat, lon);
        return Ok(ranked);
    }

    [HttpPost("vehicles/{id:int}/ai-triage")]
    public async Task<ActionResult<AiTriageResultDto>> RunAiTriage(int id, CancellationToken ct)
    {
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (vehicle is null)
            return NotFound(new { message = "Vehicle not found." });

        var recentAlerts = await db.Alerts
            .AsNoTracking()
            .Where(a => a.VehicleId == id)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Take(10)
            .ToListAsync(ct);

        var result = await aiTriageService.AnalyzeVehicleAsync(vehicle, recentAlerts, ct);
        return Ok(result);
    }
    
    [HttpPatch("vehicles/{id:int}/status")]
    public async Task<ActionResult<VehicleDto>> UpdateVehicleStatus(
        int id,
        [FromBody] UpdateVehicleStatusRequest request)
    {
        await stateCoordinator.Lock.WaitAsync();
        try
        {
            var vehicle = await db.Vehicles.Include(v => v.Alerts).FirstOrDefaultAsync(v => v.Id == id);
            if (vehicle is null)
                return NotFound(new { message = "Vehicle not found." });

            vehicle.Status = request.Status;
            vehicle.LastSeenUtc = DateTime.UtcNow;
            vehicle.SpeedKmh = request.Status == VehicleStatus.Moving
                ? (vehicle.SpeedKmh > 0 ? vehicle.SpeedKmh : 52)
                : 0;

            // Keep dispatcher's manual status change protected from random simulator flips
            stateCoordinator.MarkManualOverride(vehicle.Id, TimeSpan.FromSeconds(30));

            await db.SaveChangesAsync();

            var dto = new VehicleDto(
                vehicle.Id, vehicle.AssetCode, vehicle.Name, vehicle.DriverName, vehicle.FuelType,
                Math.Round(vehicle.Latitude, 5), Math.Round(vehicle.Longitude, 5),
                Math.Round(vehicle.SpeedKmh, 1), vehicle.HeadingDegrees,
                vehicle.FuelOrBatteryPercent, vehicle.OdometerKm,
                vehicle.Status, vehicle.LastSeenUtc,
                vehicle.Alerts.Count(a => a.Status != AlertStatus.Resolved),
                geoService.CalculateDriverSafetyScore(vehicle.Alerts)
            );

            await hubContext.Clients.All.SendAsync("VehicleUpdated", dto);

            return Ok(dto);
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }
}
