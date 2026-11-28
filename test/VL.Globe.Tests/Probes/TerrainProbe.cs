using VL.Globe.Engine.Terrain;
using Xunit.Abstractions;

namespace VL.Globe.Tests.Probes;

// By hand (VLGLOBE_PROBE=1), ROADMAP 0.2 step 1: Mapterhorn's real tiles through TerrainTiles - fetched,
// WebP decoded, the heights against summits whose height is known.
public class TerrainProbe(ITestOutputHelper output)
{
    [Probe]
    public void KnownSummitsHaveTheirHeights()
    {
        var terrain = new TerrainTiles(GlobeTerrain.Mapterhorn());
        // a globe tile at z16 wants the DEM at z14: Mapterhorn's z13, a 512-px tile split in four
        var places = new (string name, double lon, double lat, double metres)[]
        {
            ("Matterhorn", 7.65861, 45.97639, 4478),
            ("Fuji (Kengamine)", 138.72743, 35.36059, 3776),
            ("Tokyo Station", 139.76707, 35.68124, 3),
        };
        var wanted = places.Select(p => GlobeTile(p.lon, p.lat, 16)).ToList();
        for (int frame = 0; frame < 2000; frame++)
        {
            terrain.Step(wanted, frame, 6);
            if (terrain.Loading == 0 && wanted.All(w => terrain.For(w)?.Key == terrain.Want(w))) break;
            Thread.Sleep(10);
        }
        output.WriteLine($"{terrain.Requests} requests, {terrain.Bytes / 1024} KB, error: {terrain.LastError}");
        foreach (var (p, w) in places.Zip(wanted))
        {
            var dem = terrain.For(w);
            float h = terrain.Pyramid.HeightAt(p.lon, p.lat, terrain.Want(w).Zoom);
            // the highest pixel of the tile: a summit is a pixel, the given point a few metres off it
            output.WriteLine($"{p.name}: {h:F1} m at the point (known {p.metres}), DEM {dem?.Key} min {dem?.Min:F0} max {dem?.Max:F0}");
            Assert.Equal(terrain.Want(w), dem?.Key);
            Assert.InRange(dem!.Max, p.metres - 60, p.metres + 60);
        }
    }

    static TileKey GlobeTile(double lon, double lat, int zoom)
    {
        int n = 1 << zoom;
        return new TileKey(zoom, (int)((lon + 180) / 360 * n), (int)(TileGeometry.MercatorY(lat) * n));
    }
}
