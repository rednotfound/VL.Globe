using System;

namespace VL.Globe.Engine.Gpu;

// REVIEW-TERRAIN D5 (VLGLOBE_CENTROIDS=1, a probe's measure): how far the two bytes that carry a building vertex's way to
// its centroid fall short - every vertex encoded, those clamped at the bytes' reach (+-127/1024 of a tile), and by how
// much (tile units). Off unless asked: the setter only reads a static readonly bool.
internal static class CentroidStats
{
    public static readonly bool On = Environment.GetEnvironmentVariable("VLGLOBE_CENTROIDS") == "1";
    static long _all, _clamped;
    static double _overflowMax, _overflowSum;
    static readonly object Gate = new();

    public static void Add(System.Numerics.Vector2 wanted, System.Numerics.Vector2 kept)
    {
        double miss = System.Numerics.Vector2.Distance(wanted, kept);
        bool clamped = miss > 0.5 / VectorVertex.CentroidUnits * 1.5;
        lock (Gate)
        {
            _all++;
            if (!clamped) return;
            _clamped++; _overflowSum += miss; _overflowMax = Math.Max(_overflowMax, miss);
        }
    }

    public static (long all, long clamped, double meanMiss, double maxMiss) Take()
    {
        lock (Gate)
        {
            var r = (_all, _clamped, _clamped > 0 ? _overflowSum / _clamped : 0, _overflowMax);
            _all = _clamped = 0; _overflowSum = _overflowMax = 0;
            return r;
        }
    }
}
