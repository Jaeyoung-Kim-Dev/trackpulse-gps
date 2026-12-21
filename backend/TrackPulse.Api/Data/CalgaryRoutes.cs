namespace TrackPulse.Api.Data;

public static class CalgaryRoutes
{
    // Real Calgary corridor waypoints (Latitude, Longitude)
    public static readonly (double Lat, double Lon)[][] Corridors =
    [
        // 0: Deerfoot Trail (South -> Downtown -> Airport)
        [
            (50.9502, -114.0322), (50.9854, -114.0338), (51.0185, -114.0305),
            (51.0492, -114.0375), (51.0815, -114.0398), (51.1198, -114.0274)
        ],
        // 1: Crowchild Trail (SW -> Downtown -> NW)
        [
            (51.0055, -114.1180), (51.0315, -114.1155), (51.0522, -114.1102),
            (51.0738, -114.1292), (51.0985, -114.1560), (51.1245, -114.1985)
        ],
        // 2: Bow Trail & Memorial Dr (West Springs -> Downtown -> East)
        [
            (51.0565, -114.2055), (51.0532, -114.1620), (51.0472, -114.1150),
            (51.0518, -114.0715), (51.0524, -114.0285), (51.0528, -113.9820)
        ],
        // 3: Macleod Trail (South Calgary -> Downtown)
        [
            (50.9425, -114.0695), (50.9712, -114.0715), (50.9985, -114.0718),
            (51.0245, -114.0672), (51.0445, -114.0630)
        ],
        // 4: Stoney Trail NW/NE Ring
        [
            (51.1120, -114.2250), (51.1485, -114.1850), (51.1632, -114.1180),
            (51.1625, -114.0450), (51.1460, -113.9720)
        ]
    ];
}
