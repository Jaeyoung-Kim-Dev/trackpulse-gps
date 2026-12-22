using System.Collections.Concurrent;

namespace TrackPulse.Api.Services;

public class FleetStateCoordinator
{
    private readonly ConcurrentDictionary<int, DateTime> _manualOverrideUntilUtc = new();

    // Serializes simulator ticks and manual controller mutations to prevent stale snapshot overwrites
    public SemaphoreSlim Lock { get; } = new(1, 1);

    public void MarkManualOverride(int vehicleId, TimeSpan duration)
    {
        _manualOverrideUntilUtc[vehicleId] = DateTime.UtcNow.Add(duration);
    }

    public bool IsManualOverrideActive(int vehicleId)
    {
        if (!_manualOverrideUntilUtc.TryGetValue(vehicleId, out var untilUtc))
            return false;

        if (DateTime.UtcNow <= untilUtc)
            return true;

        _manualOverrideUntilUtc.TryRemove(vehicleId, out _);
        return false;
    }
}