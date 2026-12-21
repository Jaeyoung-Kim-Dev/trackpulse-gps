using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TrackPulse.Api.Models;

namespace TrackPulse.Api.Services;

public interface IFleetAiTriageService
{
    Task<AiTriageResultDto> AnalyzeVehicleAsync(Vehicle vehicle, IReadOnlyList<FleetAlert> recentAlerts, CancellationToken ct = default);
}

public class FleetAiTriageService(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<FleetAiTriageService> logger) : IFleetAiTriageService
{
    public async Task<AiTriageResultDto> AnalyzeVehicleAsync(
        Vehicle vehicle,
        IReadOnlyList<FleetAlert> recentAlerts,
        CancellationToken ct = default)
    {
        var sourceEvents = recentAlerts
            .Select(a => $"[{a.Severity}] {a.Type}{(a.DiagnosticCode is not null ? $" ({a.DiagnosticCode})" : "")}: {a.Message}")
            .ToList();

        if (sourceEvents.Count == 0)
        {
            sourceEvents.Add($"Live telemetry nominal: {vehicle.Status}, {vehicle.SpeedKmh:F0} km/h, Fuel/Battery {vehicle.FuelOrBatteryPercent:F0}%.");
        }

        string? endpoint = configuration["AiTriage:Endpoint"];
        string? apiKey = configuration["AiTriage:ApiKey"];
        string model = configuration["AiTriage:Model"] ?? "gpt-4o-mini";

        // If no external LLM key is configured, use deterministic rule-based triage ($0 cost)
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey))
        {
            return BuildRuleBasedFallback(vehicle, recentAlerts, sourceEvents);
        }

        try
        {
            // Anonymized operational prompt (no driver PII sent to external LLM per Spec US-4)
            var systemPrompt = """
                You are an enterprise fleet telematics triage assistant for Calgary fleet dispatchers.
                Respond ONLY as strict JSON with keys: riskLevel ("Low"|"Medium"|"High"|"Critical"),
                rootCauseSummary, recommendedAction, draftMessage.
                Never instruct automatic vehicle immobilization; recommend human dispatcher verification.
                """;

            var userPrompt = $"""
                Asset: {vehicle.AssetCode} ({vehicle.Name}, {vehicle.FuelType})
                Status: {vehicle.Status}, Speed: {vehicle.SpeedKmh:F1} km/h, Fuel/Battery: {vehicle.FuelOrBatteryPercent:F0}%, Odometer: {vehicle.OdometerKm} km
                Recent Events:
                {string.Join("\n", sourceEvents)}
                """;

            var requestBody = new
            {
                model,
                temperature = 0.2,
                response_format = new { type = "json_object" },
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

            using var res = await httpClient.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            string content = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? "{}";

            using var parsed = JsonDocument.Parse(content);
            var root = parsed.RootElement;

            return new AiTriageResultDto(
                vehicle.Id,
                vehicle.AssetCode,
                root.TryGetProperty("riskLevel", out var rl) ? rl.GetString() ?? "Medium" : "Medium",
                root.TryGetProperty("rootCauseSummary", out var rc) ? rc.GetString() ?? "Review active alerts." : "Review active alerts.",
                root.TryGetProperty("recommendedAction", out var ra) ? ra.GetString() ?? "Verify with operator." : "Verify with operator.",
                root.TryGetProperty("draftMessage", out var dm) ? dm.GetString() ?? "" : "",
                IsRuleBasedFallback: false,
                SourceEvents: sourceEvents,
                GeneratedAtUtc: DateTime.UtcNow
            );
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "External LLM triage unavailable; falling back to deterministic rule-based triage.");
            return BuildRuleBasedFallback(vehicle, recentAlerts, sourceEvents);
        }
    }

    private static AiTriageResultDto BuildRuleBasedFallback(
        Vehicle vehicle,
        IReadOnlyList<FleetAlert> alerts,
        List<string> sourceEvents)
    {
        bool hasCriticalDtc = alerts.Any(a => a.Status != AlertStatus.Resolved && a.Severity == AlertSeverity.Critical);
        bool hasSafetyWarning = alerts.Any(a => a.Status != AlertStatus.Resolved &&
            (a.Type == AlertType.Speeding || a.Type == AlertType.HarshBraking));
        bool isLowEnergy = vehicle.FuelOrBatteryPercent < 20;

        string riskLevel = hasCriticalDtc ? "Critical" : (hasSafetyWarning || isLowEnergy) ? "High" : alerts.Count > 0 ? "Medium" : "Low";

        string summary = hasCriticalDtc
            ? $"Unresolved critical diagnostic fault detected on {vehicle.AssetCode}. Continued operation may risk mechanical failure or roadside breakdown."
            : hasSafetyWarning
                ? $"Active driver behavior alerts detected ({alerts.Count} recent events) while operating in Calgary corridors."
                : vehicle.Status == VehicleStatus.Offline
                    ? $"Telemetry heartbeat stale since {vehicle.LastSeenUtc:HH:mm} UTC. Possible GPS unit power loss or cellular dead zone."
                    : $"Vehicle telemetry is within normal operational thresholds ({vehicle.FuelOrBatteryPercent:F0}% {vehicle.FuelType}).";

        string action = hasCriticalDtc
            ? "Exclude vehicle from new dispatch assignments, contact operator to pull over safely, and schedule shop inspection."
            : hasSafetyWarning
                ? "Acknowledge alert, review breadcrumb speed profile, and send a safety coaching reminder after shift."
                : vehicle.Status == VehicleStatus.Offline
                    ? "Confirm vehicle status via driver radio/phone before marking out of service."
                    : "No immediate intervention required; continue routine monitoring.";

        string draftMessage = hasCriticalDtc
            ? $"[Dispatch Alert] {vehicle.AssetCode}: Critical diagnostic alert detected. Please pull over safely at the next available stop and call Dispatch."
            : $"[Dispatch Check-in] {vehicle.AssetCode}: Please confirm current route status and acknowledge safety advisory when safely parked.";

        return new AiTriageResultDto(
            vehicle.Id,
            vehicle.AssetCode,
            riskLevel,
            summary,
            action,
            draftMessage,
            IsRuleBasedFallback: true,
            SourceEvents: sourceEvents,
            GeneratedAtUtc: DateTime.UtcNow
        );
    }
}
