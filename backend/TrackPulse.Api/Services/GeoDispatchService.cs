using TrackPulse.Api.Models;

namespace TrackPulse.Api.Services;

public class GeoDispatchService
{
    private const double EarthRadiusKm = 6371.0;

    /// <summary>
    /// Computes great-circle distance between two WGS84 coordinates using the Haversine formula.
    /// </summary>
    public double CalculateHaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = DegreesToRadians(lat2 - lat1);
        double dLon = DegreesToRadians(lon2 - lon1);

        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(DegreesToRadians(lat1)) * Math.Cos(DegreesToRadians(lat2)) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

        double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return Math.Round(EarthRadiusKm * c, 2);
    }

    public bool IsInsideGeofence(double lat, double lon, GeofenceZone zone)
    {
        double distanceMeters = CalculateHaversineKm(lat, lon, zone.CenterLatitude, zone.CenterLongitude) * 1000.0;
        return distanceMeters <= zone.RadiusMeters;
    }

    /// <summary>
    /// Calculates a 0-100 driver safety score from recent alerts.
    /// </summary>
    public int CalculateDriverSafetyScore(IEnumerable<FleetAlert> alerts)
    {
        int score = 100;
        foreach (var alert in alerts)
        {
            score -= alert.Type switch
            {
                AlertType.Speeding => 8,
                AlertType.HarshBraking => 10,
                AlertType.ExcessiveIdling => 4,
                AlertType.EngineDtc => alert.Severity == AlertSeverity.Critical ? 12 : 5,
                _ => 3
            };
        }

        return Math.Clamp(score, 0, 100);
    }

    /// <summary>
    /// Spec US-3: Ranks nearest eligible vehicles and excludes Offline vehicles
    /// or vehicles with unresolved Critical DTC alerts.
    /// </summary>
    public List<DispatchCandidateDto> RankEligibleVehiclesForDispatch(
        IEnumerable<Vehicle> vehicles,
        double targetLat,
        double targetLon,
        int maxResults = 5)
    {
        return vehicles
            .Where(v => v.Status != VehicleStatus.Offline)
            .Where(v => !v.Alerts.Any(a =>
                a.Status != AlertStatus.Resolved &&
                a.Severity == AlertSeverity.Critical &&
                a.Type == AlertType.EngineDtc))
            .Select(v =>
            {
                double distanceKm = CalculateHaversineKm(v.Latitude, v.Longitude, targetLat, targetLon);
                // Assume average Calgary urban dispatch speed of 45 km/h
                int etaMinutes = Math.Max(2, (int)Math.Ceiling((distanceKm / 45.0) * 60.0));
                int safetyScore = CalculateDriverSafetyScore(v.Alerts);

                return new DispatchCandidateDto(
                    v.Id,
                    v.AssetCode,
                    v.Name,
                    v.DriverName,
                    v.Status,
                    distanceKm,
                    etaMinutes,
                    safetyScore
                );
            })
            .OrderBy(c => c.DistanceKm)
            .Take(maxResults)
            .ToList();
    }

    private static double DegreesToRadians(double deg) => deg * (Math.PI / 180.0);
}
