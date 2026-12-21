using Microsoft.EntityFrameworkCore;
using TrackPulse.Api.Models;

namespace TrackPulse.Api.Data;

public static class TrackPulseSeeder
{
    public static async Task SeedAsync(TrackPulseDbContext db)
    {
        if (!await db.GeofenceZones.AnyAsync())
        {
            db.GeofenceZones.AddRange(
                new GeofenceZone
                {
                    Name = "Downtown Municipal Depot",
                    Category = "Depot",
                    CenterLatitude = 51.0486,
                    CenterLongitude = -114.0708,
                    RadiusMeters = 1800
                },
                new GeofenceZone
                {
                    Name = "YYC Airport Logistics Hub",
                    Category = "Hub",
                    CenterLatitude = 51.1215,
                    CenterLongitude = -114.0076,
                    RadiusMeters = 2500
                },
                new GeofenceZone
                {
                    Name = "West Calgary Operations Yard",
                    Category = "Depot",
                    CenterLatitude = 51.0560,
                    CenterLongitude = -114.1980,
                    RadiusMeters = 1600
                }
            );
            await db.SaveChangesAsync();
        }

        if (await db.Vehicles.AnyAsync())
            return;

        var rng = new Random(2026);
        var now = DateTime.UtcNow;

        var fleetSpecs = new (string Code, string Name, string Driver, string Fuel)[]
        {
            ("CGY-EV-101", "2025 Ford F-150 Lightning", "Liam Patel", "EV"),
            ("CGY-EV-102", "2025 Ford E-Transit Van", "Sarah Chen", "EV"),
            ("CGY-EV-103", "2024 Chevrolet BrightDrop 600", "Marcus Bell", "EV"),
            ("CGY-EV-104", "2025 Ford F-150 Lightning", "Elena Rostova", "EV"),
            ("CGY-DSL-201", "2023 Freightliner M2 Utility", "Devon Brooks", "Diesel"),
            ("CGY-DSL-202", "2024 International MV607", "Jordan Alvarez", "Diesel"),
            ("CGY-DSL-203", "2022 Ford F-550 Super Duty", "Hannah Kim", "Diesel"),
            ("CGY-DSL-204", "2024 Freightliner M2 Plow", "Noah Tremblay", "Diesel"),
            ("CGY-GAS-301", "2024 Chevrolet Silverado 1500", "Chloe Martin", "Gas"),
            ("CGY-GAS-302", "2023 RAM ProMaster 2500", "Owen Gallagher", "Gas"),
            ("CGY-GAS-303", "2024 Ford Explorer Utility", "Priya Nair", "Gas"),
            ("CGY-GAS-304", "2023 Chevrolet Silverado 1500", "Lucas Roy", "Gas"),
            ("CGY-HYB-401", "2025 Ford Maverick Hybrid", "Maya Thompson", "Hybrid"),
            ("CGY-HYB-402", "2024 Toyota RAV4 Hybrid", "Ethan Park", "Hybrid"),
            ("CGY-HYB-403", "2025 Ford Maverick Hybrid", "Zoe Campbell", "Hybrid"),
            ("CGY-EV-105", "2025 Ford E-Transit Van", "Daniel Okafor", "EV"),
            ("CGY-DSL-205", "2023 Ford F-550 Bucket Truck", "Grace Wilson", "Diesel"),
            ("CGY-GAS-305", "2024 RAM ProMaster 2500", "Ryan Morrison", "Gas")
        };

        var vehicles = new List<Vehicle>();
        for (int i = 0; i < fleetSpecs.Length; i++)
        {
            var spec = fleetSpecs[i];
            int routeIdx = i % CalgaryRoutes.Corridors.Length;
            var corridor = CalgaryRoutes.Corridors[routeIdx];
            int wpIdx = i % corridor.Length;
            var (lat, lon) = corridor[wpIdx];

            // Keep 1 vehicle offline by default to demonstrate stale-signal edge case (Spec US-3)
            var isOffline = i == fleetSpecs.Length - 1;
            var isIdling = !isOffline && i % 5 == 0;

            var vehicle = new Vehicle
            {
                AssetCode = spec.Code,
                Name = spec.Name,
                DriverName = spec.Driver,
                FuelType = spec.Fuel,
                Latitude = lat + (rng.NextDouble() - 0.5) * 0.004,
                Longitude = lon + (rng.NextDouble() - 0.5) * 0.004,
                SpeedKmh = isOffline || isIdling ? 0 : rng.Next(40, 88),
                HeadingDegrees = rng.Next(0, 360),
                FuelOrBatteryPercent = rng.Next(32, 96),
                OdometerKm = rng.Next(12_000, 118_000),
                Status = isOffline ? VehicleStatus.Offline : isIdling ? VehicleStatus.Idling : VehicleStatus.Moving,
                LastSeenUtc = isOffline ? now.AddMinutes(-14) : now,
                RouteIndex = routeIdx,
                WaypointIndex = wpIdx
            };

            vehicle.TelemetryPoints.Add(new TelemetryPoint
            {
                Latitude = vehicle.Latitude,
                Longitude = vehicle.Longitude,
                SpeedKmh = vehicle.SpeedKmh,
                HeadingDegrees = vehicle.HeadingDegrees,
                RecordedAtUtc = vehicle.LastSeenUtc
            });

            vehicles.Add(vehicle);
        }

        db.Vehicles.AddRange(vehicles);
        await db.SaveChangesAsync();

        // Seed 3 initial active alerts so the dispatcher feed is immediately populated
        var initialAlerts = new List<FleetAlert>
        {
            new()
            {
                VehicleId = vehicles[0].Id,
                Type = AlertType.EngineDtc,
                Severity = AlertSeverity.Critical,
                Status = AlertStatus.New,
                DiagnosticCode = "EV-BATT-TEMP",
                Message = "High-voltage battery thermal threshold exceeded (58°C).",
                Latitude = vehicles[0].Latitude,
                Longitude = vehicles[0].Longitude,
                CreatedAtUtc = now.AddMinutes(-4)
            },
            new()
            {
                VehicleId = vehicles[4].Id,
                Type = AlertType.Speeding,
                Severity = AlertSeverity.Warning,
                Status = AlertStatus.New,
                Message = "Sustained speed 116 km/h in 100 km/h zone on Deerfoot Trail.",
                Latitude = vehicles[4].Latitude,
                Longitude = vehicles[4].Longitude,
                CreatedAtUtc = now.AddMinutes(-9)
            },
            new()
            {
                VehicleId = vehicles[5].Id,
                Type = AlertType.ExcessiveIdling,
                Severity = AlertSeverity.Info,
                Status = AlertStatus.Acknowledged,
                Message = "Engine idling for 22 minutes at depot staging area.",
                Latitude = vehicles[5].Latitude,
                Longitude = vehicles[5].Longitude,
                CreatedAtUtc = now.AddMinutes(-18)
            }
        };

        vehicles[0].Status = VehicleStatus.Alerting;
        db.Alerts.AddRange(initialAlerts);
        await db.SaveChangesAsync();
    }
}
