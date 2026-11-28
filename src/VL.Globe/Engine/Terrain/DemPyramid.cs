using System;
using System.Collections.Generic;
using SkiaSharp;

namespace VL.Globe.Engine.Terrain;

// Terrain, ROADMAP 0.2 (docs/RESEARCH-TERRAIN.md): the heights a terrain source has delivered, on the CPU.
// One function of height for every pass (algorithm B): the GPU samples these same floats (DemAtlas) with the
// same arithmetic as Sample below, so the globe's opaque tiles, picking and the camera, built from Sample,
// lie where the GPU's layers are drawn.

/// <summary>How a DEM image's colours encode metres.</summary>
internal enum DemEncoding
{
    /// <summary>Mapzen's: (R·256 + G + B/256) − 32768. Mapterhorn, AWS Terrain Tiles.</summary>
    Terrarium,
    /// <summary>Mapbox's: −10000 + (R·65536 + G·256 + B)·0.1. Mapbox Terrain-RGB, MapTiler.</summary>
    MapboxRgb,
    /// <summary>Japan's GSI: x = R·65536 + G·256 + B; 0.01·x below 2^23, 2^23 no data, else 0.01·(x − 2^24).</summary>
    Gsi,
}

internal static class DemDecode
{
    /// <summary>Metres of one pixel; no data (GSI's 2^23, a transparent pixel) is 0, as GL JS's DEMData takes it.</summary>
    public static float Height(DemEncoding encoding, byte r, byte g, byte b, byte a = 255)
    {
        if (a == 0) return 0;
        switch (encoding)
        {
            case DemEncoding.Terrarium: return r * 256f + g + b / 256f - 32768f;
            case DemEncoding.MapboxRgb: return -10000f + (r * 65536 + g * 256 + b) * 0.1f;
            default:
                int x = (r << 16) | (g << 8) | b;
                return x == 1 << 23 ? 0 : x < 1 << 23 ? x * 0.01f : (x - (1 << 24)) * 0.01f;
        }
    }

    /// <summary>A DEM image's heights, row by row from the north-west; null when it is not a square image.</summary>
    // SkiaSharp decodes PNG and WebP (Mapterhorn's lossless WebP). Unpremultiplied and without a colour space:
    // a colour conversion or a premultiply would change the bytes that ARE the numbers.
    public static float[]? Decode(byte[] bytes, DemEncoding encoding, out int size)
    {
        size = 0;
        using var codec = SKCodec.Create(new SKMemoryStream(bytes));
        if (codec is null) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        if (info.Width != info.Height || info.Width < 2) return null;
        var result = codec.GetPixels(info, out byte[] pixels);
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput) || pixels is null) return null;
        size = info.Width;
        var heights = new float[size * size];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = Height(encoding, pixels[4 * i], pixels[4 * i + 1], pixels[4 * i + 2], pixels[4 * i + 3]);
        return heights;
    }
}

/// <summary>One 256-px DEM tile with a pixel of border all round: what the GPU samples and Sample reads.</summary>
internal sealed class DemTile
{
    public const int Size = 256, Stride = Size + 2;
    public required TileKey Key;
    /// <summary>Stride × Stride heights, metres; [(j + 1)·Stride + (i + 1)] is pixel (i, j) of the tile.</summary>
    public required float[] Heights;
    public float Min, Max;
    /// <summary>Grows whenever a border is filled from a neighbour: the GPU copy is stale then.</summary>
    public int Version;
    public int LastUsed;
}

/// <summary>The DEM tiles delivered so far, all as 256-px tiles: a 512-px source tile at z is four at z + 1.</summary>
// GL JS's DEMData: the border is the tile's own edge first ("to avoid flashing seams"), the neighbour's once
// it comes (backfillBorder). With both sides' borders from each other, a vertex on a shared edge is sampled
// from the same four values in either tile: the seam is exact at one level.
internal sealed class DemPyramid
{
    readonly Dictionary<TileKey, DemTile> _tiles = new();

    public int Count => _tiles.Count;
    public IEnumerable<DemTile> Tiles => _tiles.Values;
    public bool Contains(TileKey key) => _tiles.ContainsKey(key);
    public DemTile? Get(TileKey key) => _tiles.TryGetValue(key, out var t) ? t : null;

    /// <summary>The finest tile at or above <paramref name="key"/>.</summary>
    public DemTile? Best(TileKey key)
    {
        for (var a = key; ; a = a.Parent)
        {
            if (_tiles.TryGetValue(a, out var t)) return t;
            if (a.Zoom == 0) return null;
        }
    }

    /// <summary>The levels a source tile of <paramref name="size"/> px adds to its zoom inside (512 px: 1).</summary>
    public static int LevelsInside(int size) => Math.Max(0, System.Numerics.BitOperations.Log2((uint)Math.Max(1, size / DemTile.Size)));

    /// <summary>Adds a decoded source tile; gives back every tile whose heights changed (added, or a border filled).</summary>
    public List<DemTile> Add(TileKey source, float[] heights, int size)
    {
        var changed = new List<DemTile>();
        int levels = LevelsInside(size), parts = 1 << levels;
        var added = new List<DemTile>();
        for (int qy = 0; qy < parts; qy++)
            for (int qx = 0; qx < parts; qx++)
            {
                var key = new TileKey(source.Zoom + levels, source.X * parts + qx, source.Y * parts + qy);
                var tile = new DemTile { Key = key, Heights = new float[DemTile.Stride * DemTile.Stride] };
                float min = float.MaxValue, max = float.MinValue;
                int span = size / parts;
                for (int j = 0; j < DemTile.Size; j++)
                    for (int i = 0; i < DemTile.Size; i++)
                    {
                        int sx = qx * span + (int)((long)i * span / DemTile.Size), sy = qy * span + (int)((long)j * span / DemTile.Size);
                        float h = size == DemTile.Size ? heights[j * size + i] : heights[sy * size + sx];
                        tile.Heights[(j + 1) * DemTile.Stride + i + 1] = h;
                        if (h < min) min = h;
                        if (h > max) max = h;
                    }
                tile.Min = min; tile.Max = max;
                if (_tiles.TryGetValue(key, out var old)) tile.Version = old.Version + 1;
                _tiles[key] = tile;
                added.Add(tile);
            }
        foreach (var tile in added)
            foreach (var t in WithNeighbours(tile))
                if (!changed.Contains(t)) changed.Add(t);
        foreach (var t in changed)
        {
            FillBorder(t);
            if (!added.Contains(t)) t.Version++;
        }
        return changed;
    }

    public void Remove(TileKey key) => _tiles.Remove(key);

    // the tile and its eight neighbours at the same level that are here; x wraps at the antimeridian
    IEnumerable<DemTile> WithNeighbours(DemTile t)
    {
        yield return t;
        int n = t.Key.TilesPerSide;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int y = t.Key.Y + dy;
                if (dx == 0 && dy == 0 || y < 0 || y >= n) continue;
                if (_tiles.TryGetValue(new TileKey(t.Key.Zoom, ((t.Key.X + dx) % n + n) % n, y), out var other) && !ReferenceEquals(other, t))
                    yield return other;
            }
    }

    // Every border pixel from the pixel of the world it stands for, whichever tile of the level holds it.
    // One missing is taken in the order: that pixel; the same column held to this tile's rows; the same row
    // held to its columns; both held. Order-independent, and both sides of an edge resolve every pixel their
    // samples share to the same value - also at the corners, with the diagonal neighbour missing.
    void FillBorder(DemTile t)
    {
        const int S = DemTile.Stride, N = DemTile.Size;
        long world = (long)t.Key.TilesPerSide * N;
        long x0 = (long)t.Key.X * N, y0 = (long)t.Key.Y * N;
        for (int j = 0; j < S; j++)
            for (int i = 0; i < S; i++)
            {
                if (i > 0 && i <= N && j > 0 && j <= N) continue;
                long gx = x0 + i - 1, gy = y0 + j - 1;
                long cx = Math.Clamp(gx, x0, x0 + N - 1), cy = Math.Clamp(gy, y0, y0 + N - 1);
                t.Heights[j * S + i] = Pixel(t.Key.Zoom, gx, gy, world) ?? Pixel(t.Key.Zoom, gx, cy, world)
                    ?? Pixel(t.Key.Zoom, cx, gy, world) ?? Pixel(t.Key.Zoom, cx, cy, world) ?? 0;
            }
    }

    float? Pixel(int zoom, long gx, long gy, long world)
    {
        if (gy < 0 || gy >= world) return null;
        gx = (gx % world + world) % world;
        if (!_tiles.TryGetValue(new TileKey(zoom, (int)(gx / DemTile.Size), (int)(gy / DemTile.Size)), out var t)) return null;
        return t.Heights[((int)(gy % DemTile.Size) + 1) * DemTile.Stride + (int)(gx % DemTile.Size) + 1];
    }

    /// <summary>
    /// The height at (u, v) in the tile (0..1, v south), bilinear between pixel centres - GlobeVector.sdsl's
    /// Elevation, the same arithmetic.
    /// </summary>
    public static float Sample(DemTile t, float u, float v)
    {
        const int S = DemTile.Stride;
        float fx = u * DemTile.Size + 0.5f, fy = v * DemTile.Size + 0.5f;
        fx = Math.Clamp(fx, 0, S - 1); fy = Math.Clamp(fy, 0, S - 1);
        int x0 = Math.Min((int)MathF.Floor(fx), S - 2), y0 = Math.Min((int)MathF.Floor(fy), S - 2);
        float ax = fx - x0, ay = fy - y0;
        var h = t.Heights;
        float top = h[y0 * S + x0] * (1 - ax) + h[y0 * S + x0 + 1] * ax;
        float bottom = h[(y0 + 1) * S + x0] * (1 - ax) + h[(y0 + 1) * S + x0 + 1] * ax;
        return top * (1 - ay) + bottom * ay;
    }

    /// <summary>The height at a place given by its tile and the place in it, from the finest tile at or above <paramref name="atMost"/>.</summary>
    public float HeightAt(TileKey atMost, double u, double v)
    {
        if (Best(atMost) is not { } t) return 0;
        var r = Gpu.GpuVectorTiles.Rect(t.Key, atMost);
        return Sample(t, (float)(r.X + (r.Z - r.X) * u), (float)(r.Y + (r.W - r.Y) * v));
    }

    /// <summary>The height at a longitude and latitude (degrees) from the finest tile at or above <paramref name="zoom"/>.</summary>
    public float HeightAt(double longitude, double latitude, int zoom)
    {
        double mx = (longitude + 180) / 360, my = TileGeometry.MercatorY(latitude);
        int n = 1 << zoom;
        int x = Math.Clamp((int)Math.Floor(mx * n), 0, n - 1), y = Math.Clamp((int)Math.Floor(my * n), 0, n - 1);
        return HeightAt(new TileKey(zoom, x, y), mx * n - x, my * n - y);
    }
}
