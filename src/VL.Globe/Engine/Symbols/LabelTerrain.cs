using System;
using Stride.Core.Mathematics;

namespace VL.Globe.Engine.Symbols;

// Terrain and the labels' placement on the CPU (ROADMAP 0.2 step 2.2): GL JS projects every symbol anchor and every
// point of a line label with its elevation (symbol_elevation.ts, projection.ts). Here the same, through one place: the
// placement (LabelPlacement, LineGlyphs) asks Up for a point's position raised by the ground under it, which
// VectorRenderer sets for the time of a placement step - the render thread's, the one that also runs Update. The GPU
// raises the same anchors in GlobeSymbol.sdsl from the DEM tile it is given; the two agree to the metres a coarser
// DEM differs by, far under a collision box.
internal static class LabelTerrain
{
    /// <summary>The ground's height, metres, at an absolute direction from the globe's centre; null: the sphere.</summary>
    [ThreadStatic] public static Func<Vector3, float>? Ground;
    /// <summary>The centre (on the unit sphere) of the tile whose labels are being placed: its anchors are relative to it.</summary>
    [ThreadStatic] public static Vector3 Centre;

    /// <summary>A tile-relative point raised along its radius by the ground under it.</summary>
    public static Vector3 Up(Vector3 relative)
    {
        if (Ground is not { } ground) return relative;
        var direction = Centre + relative;
        return relative + direction * (ground(direction) / 6378137f);
    }
}
