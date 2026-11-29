using System.Text.Json;
using Xunit.Abstractions;

namespace VL.Globe.Tests.Probes;

// By hand (VLGLOBE_PROBE=1), 2026-11-29: black faces flickering in Hong Kong's buildings, not the shadows, not the halo.
// The data of a view's vector tiles, through the same filter the GPU path draws fill-extrusion with: which buildings
// share a wall's edge facing the same way (two walls in one plane, one in front of the other by nothing - they fight)
// or facing apart (back to back, culled since 82141df), and which have the same footprint twice.
// VLGLOBE_VIEW=#z/lat/lng/.. (only lat/lng used), VLGLOBE_STYLE=<style>
public class BuildingOverlapProbe(ITestOutputHelper output)
{
    [Probe]
    public void BuildingsSharingAWall()
    {
        var hash = (Environment.GetEnvironmentVariable("VLGLOBE_VIEW") ?? "#17.34/22.28200/114.15228/117.2/34.9").TrimStart('#').Split('/');
        double lat = double.Parse(hash[1], System.Globalization.CultureInfo.InvariantCulture), lon = double.Parse(hash[2], System.Globalization.CultureInfo.InvariantCulture);
        using var service = new VectorTileService(Environment.GetEnvironmentVariable("VLGLOBE_STYLE") ?? @"D:\2026_Projects\vl-globe\help\VL.Globe\Assets\liberty-3d.json");
        service.Start();
        for (int i = 0; i < 300 && service.Document is null; i++) Thread.Sleep(100);
        var style = service.Document!;
        var layer = style.Layers.First(l => l.Type == "fill-extrusion");
        var source = (VectorSource)style.Sources[layer.Source!];
        int z = Math.Min(14, source.MaxZoom), n = 1 << z;
        double wx = (lon + 180) / 360, wy = TileGeometry.MercatorY(lat);
        var key = new TileKey(z, (int)(wx * n), (int)(wy * n));
        Dictionary<string, FeatureTable>? tables = null;
        for (int i = 0; i < 300 && tables is null; i++)
        {
            bool complete = true;
            tables = style.Tile(source, key, ref complete, fetch: true);
            if (tables is null) Thread.Sleep(100);
        }
        Assert.NotNull(tables);
        var features = tables![layer.SourceLayer!];
        var ctx = new StyleContext { Zoom = 17, Document = style };
        // the rings are in world units (0..1): to the tile's 8192 a side
        (double X, double Y) T((double X, double Y) w) => ((w.X * n - key.X) * 8192, (w.Y * n - key.Y) * 8192);
        // every drawn building's outer rings' edges, by their two ends rounded to the tile's units
        var edges = new Dictionary<((long, long), (long, long)), List<int>>();
        var footprints = new Dictionary<string, List<int>>();
        var info = new Dictionary<int, string>();
        int drawn = 0;
        foreach (var f in features)
        {
            if (f.Kind != StyleFeature.Shape.Polygon) continue;
            ctx.Use(f);
            if (layer.Filter is { } filter && !Expression.FilterFeature(filter, ctx, layer.Id)) continue;
            drawn++;
            var props = string.Join(" ", f.Properties.Where(p => p.Key is "render_height" or "render_min_height" or "hide_3d" or "colour").Select(p => $"{p.Key}={p.Value}"));
            info[f.Index] = $"id {f.Id} {props}";
            foreach (var part in f.Parts)
            {
                if (part.Count == 0) continue;
                var ring = part[0];
                var pts = new List<(long, long)>();
                for (int i = 0; i < ring.Length; i++) { var u = T(ring[i]); pts.Add(((long)Math.Round(u.X * 8), (long)Math.Round(u.Y * 8))); }
                var print = string.Join(";", pts.Distinct().OrderBy(p => p));
                (footprints.TryGetValue(print, out var fl) ? fl : footprints[print] = new()).Add(f.Index);
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    if (pts[i] == pts[i + 1]) continue;
                    var e = (pts[i], pts[i + 1]);
                    (edges.TryGetValue(e, out var el) ? el : edges[e] = new()).Add(f.Index);
                }
            }
        }
        int same = 0, apart = 0;
        var samePairs = new HashSet<(int, int)>();
        foreach (var (e, owners) in edges)
        {
            if (owners.Distinct().Count() > 1) { same++; samePairs.Add((owners.Min(), owners.Max())); }
            if (edges.TryGetValue((e.Item2, e.Item1), out var back) && back.Any(b => !owners.Contains(b))) apart++;
        }
        var twice = footprints.Where(kv => kv.Value.Distinct().Count() > 1).ToList();
        output.WriteLine($"tile {key}: {drawn} buildings drawn; {same} edges shared facing the same way ({samePairs.Count} pairs), {apart / 2} back to back; {twice.Count} footprints twice");
        foreach (var (a, b) in samePairs.Take(15)) output.WriteLine($"  same way: [{info[a]}]  and  [{info[b]}]");
        foreach (var kv in twice.Take(10)) output.WriteLine($"  footprint twice: " + string.Join("  |  ", kv.Value.Distinct().Select(i => info[i])));

        // footprints that overlap (NTS), and of those the pairs with a wall in one line facing the same way, partly
        var factory = new NetTopologySuite.Geometries.GeometryFactory();
        var polys = new List<(int index, NetTopologySuite.Geometries.Geometry g, List<((double X, double Y) a, (double X, double Y) b)> walls)>();
        foreach (var f in features)
        {
            if (!info.ContainsKey(f.Index)) continue;
            foreach (var part in f.Parts)
            {
                if (part.Count == 0 || part[0].Length < 4) continue;
                var ring = part[0];
                var cs = ring.Select(p => { var u = T(p); return new NetTopologySuite.Geometries.Coordinate(u.X, u.Y); }).ToList();
                if (!cs[0].Equals2D(cs[^1])) cs.Add(cs[0].Copy());
                try
                {
                    var g = factory.CreatePolygon(cs.ToArray()).Buffer(0);
                    var walls = new List<((double, double), (double, double))>();
                    for (int i = 0; i + 1 < ring.Length; i++) walls.Add((T(ring[i]), T(ring[i + 1])));
                    polys.Add((f.Index, g, walls));
                }
                catch { }
            }
        }
        int overlapping = 0, collinear = 0;
        var examples = new List<string>();
        for (int i = 0; i < polys.Count; i++)
            for (int j = i + 1; j < polys.Count; j++)
            {
                var (ia, ga, wa) = polys[i]; var (ib, gb, wb) = polys[j];
                if (!ga.EnvelopeInternal.Intersects(gb.EnvelopeInternal)) continue;
                double area = ga.Intersection(gb).Area;
                bool shares = wa.Any(x => wb.Any(y => SameLine(x, y)));
                if (area > 1) overlapping++;
                if (shares) { collinear++; if (examples.Count < 15) examples.Add((ia == ib ? "WITHIN ONE FEATURE " : "") + $"[{info[ia]}] & [{info[ib]}], overlap {area:F0} units^2"); }
            }
        output.WriteLine($"{polys.Count} footprints: {overlapping} pairs overlap; {collinear} pairs have a wall in one line facing the same way");
        foreach (var e in examples) output.WriteLine("  " + e);

        // two walls in one line, facing the same way, overlapping along it (the tile's units; 8192 a tile)
        static bool SameLine(((double X, double Y) a, (double X, double Y) b) p, ((double X, double Y) a, (double X, double Y) b) q)
        {
            double dx = p.b.X - p.a.X, dy = p.b.Y - p.a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1) return false;
            double ux = dx / len, uy = dy / len;
            double qx = q.b.X - q.a.X, qy = q.b.Y - q.a.Y, qlen = Math.Sqrt(qx * qx + qy * qy);
            if (qlen < 1 || (ux * qx + uy * qy) / qlen < 0.9999) return false;   // same direction
            double d1 = (q.a.X - p.a.X) * uy - (q.a.Y - p.a.Y) * ux, d2 = (q.b.X - p.a.X) * uy - (q.b.Y - p.a.Y) * ux;
            if (Math.Abs(d1) > 0.5 || Math.Abs(d2) > 0.5) return false;          // on the line
            double t0 = (q.a.X - p.a.X) * ux + (q.a.Y - p.a.Y) * uy, t1 = (q.b.X - p.a.X) * ux + (q.b.Y - p.a.Y) * uy;
            return Math.Min(Math.Max(t0, t1), len) - Math.Max(Math.Min(t0, t1), 0) > 1;   // overlapping along it
        }
    }
}
