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

    // VLGLOBE_KEEP_WALLS=1 (REVIEW-TERRAIN D7, a probe's measure): every wall drawn, none left out as covered
    internal static readonly bool KeepCoveredWalls = Environment.GetEnvironmentVariable("VLGLOBE_KEEP_WALLS") == "1";

    /// <summary>The stretches of each wall that no other wall covers, in the order of <paramref name="walls"/>; null: all of it.</summary>
    // For the tests and the probe: WallCover's result as lists.
    internal static List<List<WallPiece>?> CoveredWalls(List<Wall> walls)
    {
        var cover = new WallCover();
        cover.Compute(walls);
        var result = new List<List<WallPiece>?>(walls.Count);
        for (int i = 0; i < walls.Count; i++)
            result.Add(cover.Count[i] < 0 ? null : cover.Pieces.GetRange(cover.Start[i], cover.Count[i]));
        return result;
    }

    // Another wall in its line, facing the same way, takes from it what both span where both stand. Of two, the one
    // spanning less yields (a podium's 0-8 m under a tower's part from 7 m: the podium's top metre goes); of two the
    // same, the one met later. The yielding wall's stretch keeps the heights outside the other's.
    //
    // One a builder, its buffers kept from tile to tile (2026-11-29: a list a bin, a list a cut and an array a wall were
    // 5 MB of a Hong Kong tile's 15 - garbage the collector paused the frames for while buildings loaded): the walls
    // sorted by their line's bin instead of a dictionary of lists, the cuts made between two lists used in turn.
    internal sealed class WallCover
    {
        /// <summary>The cut walls' stretches, wall after wall; a wall's are Pieces[Start .. Start + Count], sorted along it.</summary>
        public readonly List<WallPiece> Pieces = new();
        /// <summary>Per wall: where its stretches begin in Pieces, and how many (-1: the whole wall, uncut).</summary>
        public int[] Start = Array.Empty<int>(), Count = Array.Empty<int>();
        long[] _keys = Array.Empty<long>();
        int[] _order = Array.Empty<int>();
        List<WallPiece> _cur = new(), _next = new();
        static readonly IComparer<WallPiece> AlongTheWall = Comparer<WallPiece>.Create((x, y) => x.T0.CompareTo(y.T0));

        const double Near = 0.5;          // tile units (8192 a tile): ~12 cm at z14
        const double AngleBin = 0.002;    // radians
        const double Z = 0.01;            // metres

        static (int, int) Bin(in Wall w) => ((int)Math.Floor(Math.Atan2(w.Ny, w.Nx) / AngleBin), (int)Math.Floor((w.Nx * w.A.X + w.Ny * w.A.Y) / Near));
        static long Key(int angle, int distance) => ((long)angle << 32) | (uint)distance;

        public void Compute(List<Wall> walls)
        {
            int n = walls.Count;
            Pieces.Clear();
            if (Start.Length < n) { int size = Math.Max(n, Start.Length * 2); Start = new int[size]; Count = new int[size]; _keys = new long[size]; _order = new int[size]; }
            for (int i = 0; i < n; i++)
            {
                var (a, d) = Bin(walls[i]);
                _keys[i] = Key(a, d); _order[i] = i;
            }
            Array.Sort(_keys, _order, 0, n);
            // within a bin by index, as the walls were met
            for (int i = 0; i < n;)
            {
                int j = i + 1;
                while (j < n && _keys[j] == _keys[i]) j++;
                if (j - i > 1) Array.Sort(_order, i, j - i);
                i = j;
            }
            for (int i = 0; i < n; i++)
            {
                Count[i] = -1;
                var w = walls[i];
                if (w.Height <= w.Floor) continue;
                double dx = w.B.X - w.A.X, dy = w.B.Y - w.A.Y, len = Math.Sqrt(dx * dx + dy * dy);
                double ux = dx / len, uy = dy / len;
                var (ab, db) = Bin(w);
                bool cut = false;
                for (int da = -1; da <= 1; da++)
                    for (int dd = -1; dd <= 1; dd++)
                    {
                        long key = Key(ab + da, db + dd);
                        int at = Array.BinarySearch(_keys, 0, n, key);
                        if (at < 0) continue;
                        while (at > 0 && _keys[at - 1] == key) at--;
                        for (; at < n && _keys[at] == key; at++)
                        {
                            int j = _order[at];
                            if (j == i) continue;
                            var o = walls[j];
                            if (o.Height <= o.Floor) continue;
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
                            if (!cut) { cut = true; _cur.Clear(); _cur.Add(new WallPiece(0, 1, w.Floor, w.Height)); }
                            _next.Clear();
                            foreach (var piece in _cur)
                            {
                                double a = Math.Max(piece.T0, lo), b = Math.Min(piece.T1, hi);
                                if (b - a <= Near / len || Math.Min(o.Height, piece.Height) - Math.Max(o.Floor, piece.Floor) <= Z) { _next.Add(piece); continue; }
                                if (a - piece.T0 > Near / len) _next.Add(piece with { T1 = a });
                                if (o.Floor - piece.Floor > Z) _next.Add(new WallPiece(a, b, piece.Floor, Math.Min(o.Floor, piece.Height)));   // below the other
                                if (piece.Height - o.Height > Z) _next.Add(new WallPiece(a, b, Math.Max(o.Height, piece.Floor), piece.Height)); // above it
                                if (piece.T1 - b > Near / len) _next.Add(piece with { T0 = b });
                            }
                            (_cur, _next) = (_next, _cur);
                        }
                    }
                if (!cut) continue;
                _cur.Sort(AlongTheWall);
                Start[i] = Pieces.Count; Count[i] = _cur.Count;
                Pieces.AddRange(_cur);
            }
        }
    }

    sealed partial class Builder
    {

        // the stretches of each wall to draw, in ExtrusionWalls' order (WallCover), and the next wall's index
        // a worker's, kept from tile to tile as the vertex lists are (t_vertices)
        [ThreadStatic] static WallCover? t_cover;
        [ThreadStatic] static List<Wall>? t_walls;
        readonly WallCover _cover = t_cover ??= new();
        readonly List<Wall> _wallList = t_walls ??= new();
        int _wallCursor, _wallCount;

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
            var walls = _wallList;
            walls.Clear();
            foreach (var b in buildings)
            {
                if (b.Height <= b.Floor) continue;   // ExtrusionWalls builds no wall for it either
                foreach (var polygon in b.Feature.Parts)
                    for (int r = 0; r < polygon.Count; r++) RingWalls(polygon[r], r > 0, b.Floor, b.Height, walls);
            }
            _cover.Compute(walls);
            _wallCount = walls.Count;
            _wallCursor = 0;
        }

        // the next wall's stretches to draw, in ExtrusionWalls' order: where they begin in _cover.Pieces and how many;
        // -1: all of it (also past the walls prepared - a layer built without PrepareWalls)
        (int Start, int Count) NextWallPieces()
        {
            if (KeepCoveredWalls || _wallCursor >= _wallCount) return (0, -1);
            int i = _wallCursor++;
            return (_cover.Start[i], _cover.Count[i]);
        }
    }
}
