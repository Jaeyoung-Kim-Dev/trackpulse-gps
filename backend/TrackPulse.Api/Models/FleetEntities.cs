using System.ComponentModel.DataAnnotations;

namespace TrackPulse.Api.Models;

public enum VehicleStatus
{
    Moving,
    Idling,
    Alerting,
    Offline
}

public enum AlertType
{
    Speeding,
    HarshBraking,
    ExcessiveIdling,
    EngineDtc
}

public enum AlertSeverity
{
    Info,
    Warning,
    Critical
}

public enum AlertStatus
{
    New,
    Acknowledged,
    Resolved
}

public class Vehicle
{
    public int Id { get; set; }

    [MaxLength(32)]
    public required string AssetCode { get; set; }

    [MaxLength(80)]
    public required string Name { get; set; }

    [MaxLength(60)]
    public required string DriverName { get; set; }

    [MaxLength(20)]
    public required string FuelType { get; set; } // EV, Diesel, Gas, Hybrid

    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double SpeedKmh { get; set; }
    public double HeadingDegrees { get; set; }
    public double FuelOrBatteryPercent { get; set; }
    public int OdometerKm { get; set; }

    public VehicleStatus Status { get; set; } = VehicleStatus.Moving;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

    // Route index used by the Calgary corridor simulator
    public int RouteIndex { get; set; }
    public int WaypointIndex { get; set; }

    public List<TelemetryPoint> TelemetryPoints { get; set; } = new();
    public List<FleetAlert> Alerts { get; set; } = new();
}

public class TelemetryPoint
{
    public long Id { get; set; }
    public int VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double SpeedKmh { get; set; }
    public double HeadingDegrees { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
}

public class FleetAlert
{
    public int Id { get; set; }
    public int VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public AlertType Type { get; set; }
    public AlertSeverity Severity { get; set; }
    public AlertStatus Status { get; set; } = AlertStatus.New;

    [MaxLength(32)]
    public string? DiagnosticCode { get; set; } // e.g., P0300, EV-BATT-TEMP

    [MaxLength(250)]
    public required string Message { get; set; }

    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAtUtc { get; set; }
}

public class GeofenceZone
{
    public int Id { get; set; }

    [MaxLength(80)]
    public required string Name { get; set; }

    [MaxLength(40)]
    public required string Category { get; set; } // Depot, Hub, Restricted

    public double CenterLatitude { get; set; }
    public double CenterLongitude { get; set; }
    public double RadiusMeters { get; set; }
}

// --- DTOs ---

public record VehicleDto(
    int Id,
    string AssetCode,
    string Name,
    string DriverName,
    string FuelType,
    double Latitude,
    double Longitude,
    double SpeedKmh,
    double HeadingDegrees,
    double FuelOrBatteryPercent,
    int OdometerKm,
    VehicleStatus Status,
    DateTime LastSeenUtc,
    int ActiveAlertCount,
    int SafetyScore
);

public record AlertDto(
    int Id,
    int VehicleId,
    string VehicleAssetCode,
    string VehicleName,
    AlertType Type,
    AlertSeverity Severity,
    AlertStatus Status,
    string? DiagnosticCode,
    string Message,
    double Latitude,
    double Longitude,
    DateTime CreatedAtUtc
);

public record UpdateAlertStatusRequest(AlertStatus Status);

public record DispatchCandidateDto(
    int VehicleId,
    string AssetCode,
    string VehicleName,
    string DriverName,
    VehicleStatus Status,
    double DistanceKm,
    int EstimatedEtaMinutes,
    int SafetyScore
);

public record AiTriageResultDto(
    int VehicleId,
    string AssetCode,
    string RiskLevel,
    string RootCauseSummary,
    string RecommendedAction,
    string DraftMessage,
    bool IsRuleBasedFallback,
    List<string> SourceEvents,
    DateTime GeneratedAtUtc
);

public record UpdateVehicleStatusRequest(VehicleStatus Status);

public record CreateVehicleRequest(
    string AssetCode,
    string Name,
    string DriverName,
    string FuelType,
    int RouteIndex = 0,
    VehicleStatus Status = VehicleStatus.Moving,
    double FuelOrBatteryPercent = 100,
    int OdometerKm = 0
);

public record UpdateVehicleRequest(
    string AssetCode,
    string Name,
    string DriverName,
    string FuelType,
    int? RouteIndex = null,
    double? FuelOrBatteryPercent = null,
    int? OdometerKm = null
);
