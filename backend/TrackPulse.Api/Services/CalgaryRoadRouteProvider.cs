using System.Globalization;
using System.Text.Json;
using TrackPulse.Api.Data;

namespace TrackPulse.Api.Services;

public record RoadPoint(double Lat, double Lon);

public class CalgaryRoadRouteProvider(
    IHttpClientFactory httpClientFactory,
    IHostEnvironment hostEnvironment,
    ILogger<CalgaryRoadRouteProvider> logger)
{
    private static readonly string[] OsrmBaseUrls =
    [
        "https://router.project-osrm.org/route/v1/driving",
        "http://router.project-osrm.org/route/v1/driving",
        "https://routing.openstreetmap.de/routed-car/route/v1/driving"
    ];

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private List<List<RoadPoint>>? _cachedRoadRoutes;
    private bool[]? _snappedFlags;
    private bool _allSnapped;
    private DateTime _nextRetryUtc = DateTime.MinValue;

    // Separate cache file for seamless one-way closed loops (no U-turns)
    private string CacheFilePath =>
        Path.Combine(hostEnvironment.ContentRootPath, "Data", "calgary-roads-loops.json");

    public async Task<(IReadOnlyList<RoadPoint> Points, bool IsRoadSnapped)> GetRoadCorridorAsync(
        int routeIndex,
        CancellationToken ct)
    {
        if (_cachedRoadRoutes is null || (!_allSnapped && DateTime.UtcNow >= _nextRetryUtc))
        {
            await InitializeRoutesAsync(ct);
        }

        int idx = Math.Abs(routeIndex) % _cachedRoadRoutes!.Count;
        return (_cachedRoadRoutes[idx], _snappedFlags![idx]);
    }

    private async Task InitializeRoutesAsync(CancellationToken ct)
    {
        await _initLock.WaitAsync(ct);
        try
        {
            if (_cachedRoadRoutes is not null && (_allSnapped || DateTime.UtcNow < _nextRetryUtc))
                return;

            // 1. Load any previously saved closed-loop corridors from disk
            if (_cachedRoadRoutes is null)
            {
                _cachedRoadRoutes = CalgaryRoutes.Corridors
                    .Select(c => c.Select(p => new RoadPoint(p.Lat, p.Lon)).ToList())
                    .ToList();
                _snappedFlags = new bool[CalgaryRoutes.Corridors.Length];

                if (File.Exists(CacheFilePath))
                {
                    try
                    {
                        var json = await File.ReadAllTextAsync(CacheFilePath, ct);
                        var loaded = JsonSerializer.Deserialize<List<List<RoadPoint>>>(json);
                        if (loaded is not null && loaded.Count == CalgaryRoutes.Corridors.Length)
                        {
                            for (int i = 0; i < loaded.Count; i++)
                            {
                                if (loaded[i].Count > CalgaryRoutes.Corridors[i].Length * 2)
                                {
                                    _cachedRoadRoutes[i] = loaded[i];
                                    _snappedFlags[i] = true;
                                }
                            }

                            int preloaded = _snappedFlags.Count(x => x);
                            if (preloaded == CalgaryRoutes.Corridors.Length)
                            {
                                _allSnapped = true;
                                logger.LogInformation("Loaded all {Count} no-U-turn Calgary road loops from {Path}.",
                                    preloaded, CacheFilePath);
                                return;
                            }

                            if (preloaded > 0)
                            {
                                logger.LogInformation("Resuming OSRM loop sync: {Loaded}/{Total} loaded from cache.",
                                    preloaded, CalgaryRoutes.Corridors.Length);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Failed to read cached road loop file; starting fresh.");
                    }
                }
            }

            // 2. Fetch remaining corridors as closed one-way loops with continue_straight=true
            var client = httpClientFactory.CreateClient("OsrmRouting");
            int previouslySnapped = _snappedFlags!.Count(x => x);
            bool madeRequest = false;

            for (int i = 0; i < CalgaryRoutes.Corridors.Length; i++)
            {
                if (_snappedFlags[i])
                    continue;

                if (madeRequest)
                {
                    await Task.Delay(2500, ct);
                }
                madeRequest = true;

                var waypoints = CalgaryRoutes.Corridors[i]
                    .Select(p => new RoadPoint(p.Lat, p.Lon))
                    .ToList();

                var snapped = await TryFetchClosedLoopWithFallbackAsync(client, waypoints, i, ct);
                if (snapped is not null)
                {
                    _cachedRoadRoutes[i] = snapped;
                    _snappedFlags[i] = true;
                }
            }

            int snappedCount = _snappedFlags.Count(x => x);
            _allSnapped = snappedCount == CalgaryRoutes.Corridors.Length;

            if (snappedCount > previouslySnapped)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CacheFilePath)!);
                var json = JsonSerializer.Serialize(_cachedRoadRoutes);
                await File.WriteAllTextAsync(CacheFilePath, json, ct);
            }

            if (_allSnapped)
            {
                logger.LogInformation("Saved all {Count} no-U-turn Calgary road loops to {Path}.",
                    snappedCount, CacheFilePath);
            }
            else
            {
                _nextRetryUtc = DateTime.UtcNow.AddSeconds(20);
                logger.LogWarning(
                    "Snapped {Snapped}/{Total} road loops so far (progress saved). Retrying remaining in 20s.",
                    snappedCount, CalgaryRoutes.Corridors.Length);
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<List<RoadPoint>?> TryFetchClosedLoopWithFallbackAsync(
        HttpClient client,
        IReadOnlyList<RoadPoint> waypoints,
        int corridorIndex,
        CancellationToken ct)
    {
        // Append W0 and W1 so OSRM enforces continue_straight=true across the loop seam too.
        // Keeping legs[1..N] yields a seamless closed loop W1 -> W2 -> ... -> Wlast -> W0 -> W1.
        var loopWaypoints = new List<RoadPoint>(waypoints);
        bool useSeamlessLoop = waypoints.Count >= 2;
        if (useSeamlessLoop)
        {
            loopWaypoints.Add(waypoints[0]);
            loopWaypoints.Add(waypoints[1]);
        }

        var coordsParam = string.Join(";", loopWaypoints.Select(p =>
            $"{p.Lon.ToString(CultureInfo.InvariantCulture)},{p.Lat.ToString(CultureInfo.InvariantCulture)}"));

        for (int serverIdx = 0; serverIdx < OsrmBaseUrls.Length; serverIdx++)
        {
            var url = $"{OsrmBaseUrls[serverIdx]}/{coordsParam}?overview=full&geometries=geojson&continue_straight=true&steps=true";
            try
            {
                using var response = await client.GetAsync(url, ct);

                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("OSRM loop #{Index} (server {Server}) returned {StatusCode}.",
                        corridorIndex, serverIdx + 1, response.StatusCode);
                    await Task.Delay(2000, ct);
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

                if (!doc.RootElement.TryGetProperty("routes", out var routesEl) || routesEl.GetArrayLength() == 0)
                    continue;

                var route0 = routesEl[0];
                var roadPoints = new List<RoadPoint>();

                if (useSeamlessLoop &&
                    route0.TryGetProperty("legs", out var legsEl) &&
                    legsEl.GetArrayLength() >= waypoints.Count + 1)
                {
                    // Skip leg[0] (warm-up W0 -> W1) and stitch legs[1..N] into a seamless closed circuit
                    for (int legIdx = 1; legIdx < legsEl.GetArrayLength(); legIdx++)
                    {
                        var stepsEl = legsEl[legIdx].GetProperty("steps");
                        foreach (var step in stepsEl.EnumerateArray())
                        {
                            var coordsEl = step.GetProperty("geometry").GetProperty("coordinates");
                            foreach (var coord in coordsEl.EnumerateArray())
                            {
                                var pt = new RoadPoint(coord[1].GetDouble(), coord[0].GetDouble());
                                if (roadPoints.Count == 0 ||
                                    Math.Abs(roadPoints[^1].Lat - pt.Lat) > 1e-7 ||
                                    Math.Abs(roadPoints[^1].Lon - pt.Lon) > 1e-7)
                                {
                                    roadPoints.Add(pt);
                                }
                            }
                        }
                    }

                    // Drop redundant closing vertex if it duplicates the loop start
                    if (roadPoints.Count > 2 &&
                        Math.Abs(roadPoints[^1].Lat - roadPoints[0].Lat) < 1e-5 &&
                        Math.Abs(roadPoints[^1].Lon - roadPoints[0].Lon) < 1e-5)
                    {
                        roadPoints.RemoveAt(roadPoints.Count - 1);
                    }
                }
                else
                {
                    var coordsEl = route0.GetProperty("geometry").GetProperty("coordinates");
                    foreach (var coord in coordsEl.EnumerateArray())
                    {
                        roadPoints.Add(new RoadPoint(coord[1].GetDouble(), coord[0].GetDouble()));
                    }
                }

                if (roadPoints.Count > waypoints.Count * 2)
                {
                    logger.LogInformation("Corridor #{Index} built closed loop with {Count} vertices (server {Server}).",
                        corridorIndex, roadPoints.Count, serverIdx + 1);
                    return roadPoints;
                }
            }
            catch (Exception ex)
            {
                var detail = ex.InnerException?.Message ?? ex.Message;
                logger.LogWarning("OSRM loop #{Index} (server {Server}) failed: {Detail}",
                    corridorIndex, serverIdx + 1, detail);
                await Task.Delay(2000, ct);
            }
        }

        return null;
    }
}
