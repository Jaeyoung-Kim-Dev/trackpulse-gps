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
    FleetStateCoordinator stateCoordinator,
    CalgaryRoadRouteProvider roadRouteProvider) : ControllerBase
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

    [HttpPost("vehicles")]
    public async Task<ActionResult<VehicleDto>> CreateVehicle(
        [FromBody] CreateVehicleRequest request,
        CancellationToken ct)
    {
        var assetCode = request.AssetCode?.Trim().ToUpperInvariant();
        var name = request.Name?.Trim();
        var driverName = request.DriverName?.Trim();
        var fuelType = string.IsNullOrWhiteSpace(request.FuelType) ? "EV" : request.FuelType.Trim();

        if (string.IsNullOrWhiteSpace(assetCode) ||
            string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(driverName))
        {
            return BadRequest(new { message = "Asset code, vehicle name, and driver name are required." });
        }

        // Prevent creating a vehicle directly in Alerting state without an active alert
        var initialStatus = request.Status == VehicleStatus.Alerting
            ? VehicleStatus.Idling
            : request.Status;

        await stateCoordinator.Lock.WaitAsync(ct);
        try
        {
            bool exists = await db.Vehicles
                .AnyAsync(v => v.AssetCode.ToUpper() == assetCode, ct);

            if (exists)
            {
                return Conflict(new { message = $"Asset code '{assetCode}' already exists." });
            }

            int routeCount = Math.Max(1, CalgaryRoutes.Corridors.Length);
            int safeRouteIndex = Math.Abs(request.RouteIndex) % routeCount;
            var (road, _) = await roadRouteProvider.GetRoadCorridorAsync(safeRouteIndex, ct);

            // Spawn directly on a road vertex along the chosen Calgary loop
            int startIdx = road.Count > 1 ? Random.Shared.Next(road.Count) : 0;
            int nextIdx = road.Count > 1 ? (startIdx + 1) % road.Count : 0;
            var spawn = road.Count > 0 ? road[startIdx] : new RoadPoint(51.0486, -114.0708);

            var now = DateTime.UtcNow;
            var vehicle = new Vehicle
            {
                AssetCode = assetCode,
                Name = name,
                DriverName = driverName,
                FuelType = fuelType,
                RouteIndex = safeRouteIndex,
                WaypointIndex = nextIdx,
                Latitude = spawn.Lat,
                Longitude = spawn.Lon,
                SpeedKmh = initialStatus == VehicleStatus.Moving ? 55 : 0,
                HeadingDegrees = 0,
                FuelOrBatteryPercent = Math.Clamp(Math.Round(request.FuelOrBatteryPercent, 1), 10, 100),
                OdometerKm = Math.Max(0, request.OdometerKm),
                Status = initialStatus,
                LastSeenUtc = now
            };

            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync(ct);

            // Seed an initial telemetry point so the gradient trail appears immediately on the next tick
            db.TelemetryPoints.Add(new TelemetryPoint
            {
                VehicleId = vehicle.Id,
                Latitude = vehicle.Latitude,
                Longitude = vehicle.Longitude,
                SpeedKmh = vehicle.SpeedKmh,
                HeadingDegrees = vehicle.HeadingDegrees,
                RecordedAtUtc = now
            });
            await db.SaveChangesAsync(ct);

            // Protect the chosen initial status briefly from random Moving <-> Idling flips
            stateCoordinator.MarkManualOverride(vehicle.Id, TimeSpan.FromSeconds(30));

            var dto = new VehicleDto(
                vehicle.Id, vehicle.AssetCode, vehicle.Name, vehicle.DriverName, vehicle.FuelType,
                Math.Round(vehicle.Latitude, 5), Math.Round(vehicle.Longitude, 5),
                Math.Round(vehicle.SpeedKmh, 1), vehicle.HeadingDegrees,
                vehicle.FuelOrBatteryPercent, vehicle.OdometerKm,
                vehicle.Status, vehicle.LastSeenUtc,
                0,
                100
            );

            await hubContext.Clients.All.SendAsync("VehicleCreated", dto, ct);

            return CreatedAtAction(nameof(GetVehicles), new { id = vehicle.Id }, dto);
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }
    
        [HttpPut("vehicles/{id:int}")]
    public async Task<ActionResult<VehicleDto>> UpdateVehicle(
        int id,
        [FromBody] UpdateVehicleRequest request,
        CancellationToken ct)
    {
        var assetCode = request.AssetCode?.Trim().ToUpperInvariant();
        var name = request.Name?.Trim();
        var driverName = request.DriverName?.Trim();
        var fuelType = string.IsNullOrWhiteSpace(request.FuelType) ? "EV" : request.FuelType.Trim();

        if (string.IsNullOrWhiteSpace(assetCode) ||
            string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(driverName))
        {
            return BadRequest(new { message = "Asset code, vehicle name, and driver name are required." });
        }

        await stateCoordinator.Lock.WaitAsync(ct);
        try
        {
            var vehicle = await db.Vehicles
                .Include(v => v.Alerts)
                .FirstOrDefaultAsync(v => v.Id == id, ct);

            if (vehicle is null)
                return NotFound(new { message = "Vehicle not found." });

            bool duplicateCode = await db.Vehicles
                .AnyAsync(v => v.Id != id && v.AssetCode.ToUpper() == assetCode, ct);

            if (duplicateCode)
                return Conflict(new { message = $"Asset code '{assetCode}' already exists." });

            vehicle.AssetCode = assetCode;
            vehicle.Name = name;
            vehicle.DriverName = driverName;
            vehicle.FuelType = fuelType;

            if (request.FuelOrBatteryPercent.HasValue)
            {
                vehicle.FuelOrBatteryPercent = Math.Clamp(Math.Round(request.FuelOrBatteryPercent.Value, 1), 10, 100);
            }

            if (request.OdometerKm.HasValue)
            {
                vehicle.OdometerKm = Math.Max(0, request.OdometerKm.Value);
            }

            // Reassign to a new Calgary road loop only when explicitly changed
            if (request.RouteIndex.HasValue)
            {
                int routeCount = Math.Max(1, CalgaryRoutes.Corridors.Length);
                int safeRouteIndex = Math.Abs(request.RouteIndex.Value) % routeCount;

                if (safeRouteIndex != vehicle.RouteIndex)
                {
                    var (road, _) = await roadRouteProvider.GetRoadCorridorAsync(safeRouteIndex, ct);
                    int startIdx = road.Count > 1 ? Random.Shared.Next(road.Count) : 0;
                    int nextIdx = road.Count > 1 ? (startIdx + 1) % road.Count : 0;
                    var spawn = road.Count > 0 ? road[startIdx] : new RoadPoint(51.0486, -114.0708);

                    vehicle.RouteIndex = safeRouteIndex;
                    vehicle.WaypointIndex = nextIdx;
                    vehicle.Latitude = spawn.Lat;
                    vehicle.Longitude = spawn.Lon;
                }
            }

            vehicle.LastSeenUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var dto = new VehicleDto(
                vehicle.Id, vehicle.AssetCode, vehicle.Name, vehicle.DriverName, vehicle.FuelType,
                Math.Round(vehicle.Latitude, 5), Math.Round(vehicle.Longitude, 5),
                Math.Round(vehicle.SpeedKmh, 1), vehicle.HeadingDegrees,
                vehicle.FuelOrBatteryPercent, vehicle.OdometerKm,
                vehicle.Status, vehicle.LastSeenUtc,
                vehicle.Alerts.Count(a => a.Status != AlertStatus.Resolved),
                geoService.CalculateDriverSafetyScore(vehicle.Alerts)
            );

            await hubContext.Clients.All.SendAsync("VehicleUpdated", dto, ct);

            return Ok(dto);
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
    }

    [HttpDelete("vehicles/{id:int}")]
    public async Task<IActionResult> DeleteVehicle(int id, CancellationToken ct)
    {
        await stateCoordinator.Lock.WaitAsync(ct);
        try
        {
            var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == id, ct);
            if (vehicle is null)
                return NotFound(new { message = "Vehicle not found." });

            // Explicitly delete dependent records before decommissioning the asset
            var telemetryPoints = await db.TelemetryPoints
                .Where(t => t.VehicleId == id)
                .ToListAsync(ct);
            var alerts = await db.Alerts
                .Where(a => a.VehicleId == id)
                .ToListAsync(ct);

            if (telemetryPoints.Count > 0)
                db.TelemetryPoints.RemoveRange(telemetryPoints);
            if (alerts.Count > 0)
                db.Alerts.RemoveRange(alerts);

            db.Vehicles.Remove(vehicle);
            await db.SaveChangesAsync(ct);

            await hubContext.Clients.All.SendAsync("VehicleDeleted", id, ct);

            return NoContent();
        }
        finally
        {
            stateCoordinator.Lock.Release();
        }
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
