using System;
using System.Collections.Generic;

namespace VL.Globe.Engine.Gpu;

// Walls one building's wall hides (2026-11-29, the user: black faces flickering all over Hong Kong). OSM's buildings
// overlap - a 4 m podium under the towers on it, parts of a building drawn as buildings of their own - and where two
// walls lie in one plane facing the same way, one inside the other's height, the two were drawn on the same pixels
// with depths a float's rounding apart: whichever won changed as the camera moved, and their shading differs (the
// wall's gradient and its foot's shade go by its own height). Counted in one tile of Central (BuildingOverlapProbe):
// 93 pairs of buildings, 404 such walls. GL JS draws them both; here the hidden one is left out where it is hidden.
//
// A layer's walls are collected once before its buildings are built (CoveredWalls), in the order ExtrusionWalls
// meets them; each is cut to the stretches no other wall in its line covers - the same direction, the same side
// out, a height range holding its own (the larger one kept; of two the same, the one met first).
internal static partial class VectorBucketBuilder
{
    /// <summary>A building's wall: its ends (tile units), its height range, its outward normal.</summary>
    internal readonly record struct Wall((double X, double Y) A, (double X, double Y) B, double Floor, double Height, double Nx, double Ny);

    /// <summary>A stretch of a wall to draw: along it (0..1), and the heights it spans there.</summary>
    internal readonly record struct WallPiece(double T0, double T1, double Floor, double Height);

    /// <summary>The stretches of each wall that no other wall covers, in the order of <paramref name="walls"/>; null: all of it.</summary>
    // Another wall in its line, facing the same way, takes from it what both span where both stand. Of two, the one
    // spanning less yields (a podium's 0-8 m under a tower's part from 7 m: the podium's top metre goes); of two the
    // same, the one met later. The yielding wall's stretch keeps the heights outside the other's.
    internal static List<List<WallPiece>?> CoveredWalls(List<Wall> walls)
    {
        const double Near = 0.5;          // tile units (8192 a tile): ~12 cm at z14
        const double AngleBin = 0.002;    // radians
        const double Z = 0.01;            // metres
        var lines = new Dictionary<(int, int), List<int>>();
        (int, int) Bin(in Wall w) => ((int)Math.Floor(Math.Atan2(w.Ny, w.Nx) / AngleBin), (int)Math.Floor((w.Nx * w.A.X + w.Ny * w.A.Y) / Near));
        for (int i = 0; i < walls.Count; i++)
        {
            if (walls[i].Height <= walls[i].Floor) continue;
            var k = Bin(walls[i]);
            (lines.TryGetValue(k, out var l) ? l : lines[k] = new()).Add(i);
        }
        var result = new List<List<WallPiece>?>(walls.Count);
        for (int i = 0; i < walls.Count; i++)
        {
            var w = walls[i];
            result.Add(null);
            if (w.Height <= w.Floor) continue;
            double dx = w.B.X - w.A.X, dy = w.B.Y - w.A.Y, len = Math.Sqrt(dx * dx + dy * dy);
            double ux = dx / len, uy = dy / len;
            var (ab, db) = Bin(w);
            List<WallPiece>? pieces = null;
            for (int da = -1; da <= 1; da++)
                for (int dd = -1; dd <= 1; dd++)
                {
                    if (!lines.TryGetValue((ab + da, db + dd), out var near)) continue;
                    foreach (int j in near)
                    {
                        if (j == i) continue;
                        var o = walls[j];
                        if (o.Nx * w.Nx + o.Ny * w.Ny < 0.99995) continue;                         // facing the same way
                        if (Math.Abs((o.A.X - w.A.X) * uy - (o.A.Y - w.A.Y) * ux) > Near) continue;   // in its line
                        if (Math.Abs((o.B.X - w.A.X) * uy - (o.B.Y - w.A.Y) * ux) > Near) continue;
                        if (Math.Min(o.Height, w.Height) - Math.Max(o.Floor, w.Floor) <= Z) continue;  // standing together
                        double spanO = o.Height - o.Floor, spanW = w.Height - w.Floor;
                        bool yields = Math.Abs(spanO - spanW) < Z ? j < i : spanO > spanW;
                        if (!yields) continue;
                        double t0 = ((o.A.X - w.A.X) * ux + (o.A.Y - w.A.Y) * uy) / len, t1 = ((o.B.X - w.A.X) * ux + (o.B.Y - w.A.Y) * uy) / len;
                        double lo = Math.Max(0, Math.Min(t0, t1)), hi = Math.Min(1, Math.Max(t0, t1));
                        if (hi - lo <= Near / len) continue;
                        pieces ??= new() { new WallPiece(0, 1, w.Floor, w.Height) };
                        var next = new List<WallPiece>(pieces.Count + 2);
                        foreach (var p in pieces)
                        {
                            double a = Math.Max(p.T0, lo), b = Math.Min(p.T1, hi);
                            if (b - a <= Near / len || Math.Min(o.Height, p.Height) - Math.Max(o.Floor, p.Floor) <= Z) { next.Add(p); continue; }
                            if (a - p.T0 > Near / len) next.Add(p with { T1 = a });
                            if (o.Floor - p.Floor > Z) next.Add(new WallPiece(a, b, p.Floor, Math.Min(o.Floor, p.Height)));   // below the other
                            if (p.Height - o.Height > Z) next.Add(new WallPiece(a, b, Math.Max(o.Height, p.Floor), p.Height)); // above it
                            if (p.T1 - b > Near / len) next.Add(p with { T0 = b });
                        }
                        pieces = next;
                    }
                }
            if (pieces is not null) { pieces.Sort((x, y) => x.T0.CompareTo(y.T0)); result[i] = pieces; }
        }
        return result;
    }

    sealed partial class Builder
    {

        // for each wall in ExtrusionWalls' order, the stretches of it to draw (0..1 along it); null: all of it
        List<List<WallPiece>?>? _wallPieces;
        int _wallCursor;

        /// <summary>Every wall of a ring, in ExtrusionWalls' order: the ring's points as it builds them, its outward normals.</summary>
        void RingWalls(VL.Globe.Engine.VectorTiles.Ring ring, bool hole, double floor, double height, List<Wall> into)
        {
            var pts = _ringWalls;
            pts.Clear();
            foreach (var (x, y) in ring)
            {
                var c = Local(x, y);
                if (pts.Count == 0 || pts[^1] != c) pts.Add(c);
            }
            if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 3) return;
            double area = 0;
            for (int i = 0; i < pts.Count; i++) { var a = pts[i]; var b = pts[(i + 1) % pts.Count]; area += a.X * b.Y - b.X * a.Y; }
            double side = (area > 0 ? 1 : -1) * (hole ? -1 : 1);
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len == 0) continue;
                into.Add(new Wall(a, b, floor, height, side * dy / len, side * -dx / len));
            }
        }
        readonly List<(double X, double Y)> _ringWalls = new();

        /// <summary>Before an extrusion layer's buildings: their walls, and the stretches of each another wall hides.</summary>
        void PrepareWalls(List<Building> buildings)
        {
            var walls = new List<Wall>();
            foreach (var b in buildings)
            {
                if (b.Height <= b.Floor) continue;   // ExtrusionWalls builds no wall for it either
                foreach (var polygon in b.Feature.Parts)
                    for (int r = 0; r < polygon.Count; r++) RingWalls(polygon[r], r > 0, b.Floor, b.Height, walls);
            }
            _wallPieces = CoveredWalls(walls);
            _wallCursor = 0;
        }

        // the next wall's stretches to draw, in ExtrusionWalls' order; null: all of it
        List<WallPiece>? NextWallPieces() => _wallPieces is { } p && _wallCursor < p.Count ? p[_wallCursor++] : null;
    }
}
