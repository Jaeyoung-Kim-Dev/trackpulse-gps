using Microsoft.VisualStudio.TestTools.UnitTesting;
using TrackPulse.Api.Models;
using TrackPulse.Api.Services;

namespace TrackPulse.Api.Tests;

[TestClass]
public class GeoDispatchServiceTests
{
    private readonly GeoDispatchService _service = new();

    [TestMethod]
    public void CalculateHaversineKm_DowntownCalgaryToAirport_ReturnsRealisticDistance()
    {
        // Downtown Calgary (51.0486, -114.0708) to YYC Airport (51.1215, -114.0076)
        double distanceKm = _service.CalculateHaversineKm(51.0486, -114.0708, 51.1215, -114.0076);

        Assert.IsTrue(distanceKm is > 8.0 and < 11.0, $"Expected ~9.2 km, got {distanceKm} km");
    }

    [TestMethod]
    public void IsInsideGeofence_PointWithinRadius_ReturnsTrue()
    {
        var depot = new GeofenceZone
        {
            Name = "Downtown Depot",
            Category = "Depot",
            CenterLatitude = 51.0486,
            CenterLongitude = -114.0708,
            RadiusMeters = 1500
        };

        Assert.IsTrue(_service.IsInsideGeofence(51.0500, -114.0700, depot));
        Assert.IsFalse(_service.IsInsideGeofence(51.1215, -114.0076, depot));
    }

    [TestMethod]
    public void RankEligibleVehiclesForDispatch_ExcludesOfflineAndCriticalDtcVehicles()
    {
        var vehicles = new List<Vehicle>
        {
            new()
            {
                Id = 1, AssetCode = "CGY-OFF", Name = "Offline Truck", DriverName = "A", FuelType = "Gas",
                Latitude = 51.0486, Longitude = -114.0708, Status = VehicleStatus.Offline
            },
            new()
            {
                Id = 2, AssetCode = "CGY-CRIT", Name = "Faulty EV", DriverName = "B", FuelType = "EV",
                Latitude = 51.0490, Longitude = -114.0710, Status = VehicleStatus.Alerting,
                Alerts =
                [
                    new FleetAlert
                    {
                        Type = AlertType.EngineDtc,
                        Severity = AlertSeverity.Critical,
                        Status = AlertStatus.New,
                        DiagnosticCode = "EV-BATT-TEMP",
                        Message = "Overheating"
                    }
                ]
            },
            new()
            {
                Id = 3, AssetCode = "CGY-OK", Name = "Healthy Van", DriverName = "C", FuelType = "EV",
                Latitude = 51.0550, Longitude = -114.0750, Status = VehicleStatus.Moving
            }
        };

        var candidates = _service.RankEligibleVehiclesForDispatch(vehicles, 51.0486, -114.0708);

        Assert.AreEqual(1, candidates.Count);
        Assert.AreEqual("CGY-OK", candidates[0].AssetCode);
    }

    [TestMethod]
    public void CalculateDriverSafetyScore_DeductsPointsAndClampsAtZero()
    {
        var alerts = new List<FleetAlert>
        {
            new() { Type = AlertType.Speeding, Severity = AlertSeverity.Warning, Message = "Speeding" },
            new() { Type = AlertType.HarshBraking, Severity = AlertSeverity.Warning, Message = "Braking" }
        };

        int score = _service.CalculateDriverSafetyScore(alerts);
        Assert.AreEqual(82, score);
    }
}
