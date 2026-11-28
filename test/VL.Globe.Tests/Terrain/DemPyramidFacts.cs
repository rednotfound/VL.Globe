using SkiaSharp;
using VL.Globe.Engine.Terrain;

namespace VL.Globe.Tests.Terrain;

// ROADMAP 0.2 step 1.1: the heights a terrain source delivers, decoded and kept on the CPU (DemPyramid).
// Synthetic tiles only: a known surface encoded as a source would, decoded back - no network, no fixture.
public class DemPyramidFacts
{
    // a smooth surface over the whole world in Mercator (0..1), metres
    static float Surface(double mx, double my) => (float)(1000 * Math.Sin(mx * 40) * Math.Cos(my * 30) + 500);

    // a source tile of the surface, `size` px, pixel centres as a server samples them
    static float[] SourceTile(TileKey key, int size)
    {
        var h = new float[size * size];
        double n = key.TilesPerSide;
        for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
                h[j * size + i] = Surface((key.X + (i + 0.5) / size) / n, (key.Y + (j + 0.5) / size) / n);
        return h;
    }

    static byte[] TerrariumPng(float[] heights, int size)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
            {
                double v = heights[j * size + i] + 32768;
                int whole = (int)Math.Floor(v);
                bitmap.SetPixel(i, j, new SKColor((byte)(whole >> 8), (byte)(whole & 255), (byte)Math.Floor((v - whole) * 256), 255));
            }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void TheThreeEncodingsDecodeTheirOwnZero()
    {
        Assert.Equal(0f, DemDecode.Height(TerrainEncoding.Terrarium, 128, 0, 0));
        Assert.Equal(0f, DemDecode.Height(TerrainEncoding.MapboxRgb, 1, 134, 160), 3);
        Assert.Equal(1f, DemDecode.Height(TerrainEncoding.Gsi, 0, 0, 100), 4);
        Assert.Equal(0f, DemDecode.Height(TerrainEncoding.Gsi, 128, 0, 0));           // GSI's no data
        Assert.Equal(-0.01f, DemDecode.Height(TerrainEncoding.Gsi, 255, 255, 255), 4); // below sea level
        Assert.Equal(3776.25f, DemDecode.Height(TerrainEncoding.Terrarium, 142, 192, 64));
        Assert.Equal(0f, DemDecode.Height(TerrainEncoding.Terrarium, 200, 7, 7, a: 0)); // transparent: no data
    }

    [Fact]
    public void ATerrariumPngDecodesToItsHeights()
    {
        var key = new TileKey(10, 909, 403);
        var heights = SourceTile(key, 256);
        var decoded = DemDecode.Decode(TerrariumPng(heights, 256), TerrainEncoding.Terrarium, out int size);
        Assert.NotNull(decoded);
        Assert.Equal(256, size);
        for (int i = 0; i < heights.Length; i += 97) Assert.Equal(heights[i], decoded![i], 0.004f);
    }

    [Fact]
    public void A512PxTileIsFourAtTheNextZoom()
    {
        var pyramid = new DemPyramid();
        var source = new TileKey(9, 454, 201);
        var changed = pyramid.Add(source, SourceTile(source, 512), 512);
        Assert.Equal(4, pyramid.Count);
        Assert.Equal(4, changed.Count);
        for (int c = 0; c < 4; c++) Assert.True(pyramid.Contains(source.Child(c)));
        // a pixel of the south-east quarter is the source's pixel there
        var se = pyramid.Get(source.Child(3))!;
        float expected = Surface((source.X + (256 + 10 + 0.5) / 512) / 512.0, (source.Y + (256 + 20 + 0.5) / 512) / 512.0);
        Assert.Equal(expected, se.Heights[(20 + 1) * DemTile.Stride + 10 + 1], 0.01f);
    }

    [Fact]
    public void NeighboursSampleTheirSharedEdgeAlike()
    {
        var pyramid = new DemPyramid();
        var a = new TileKey(10, 909, 403);
        var b = new TileKey(10, 910, 403);   // east of a
        pyramid.Add(a, SourceTile(a, 256), 256);
        var changed = pyramid.Add(b, SourceTile(b, 256), 256);
        Assert.Contains(changed, t => t.Key == a);   // a's border filled: its GPU copy is stale
        var ta = pyramid.Get(a)!; var tb = pyramid.Get(b)!;
        for (float v = 0; v <= 1; v += 1 / 37f)
            Assert.Equal(DemPyramid.Sample(ta, 1, v), DemPyramid.Sample(tb, 0, v));
        // and the shared edge is the surface there, not the tile's own edge held flat
        double mx = (a.X + 1.0) / 1024, my = (a.Y + 0.5) / 1024;
        Assert.Equal(Surface(mx, my), DemPyramid.Sample(ta, 1, 0.5f), 2f);
    }

    [Fact]
    public void ALoneTileHoldsItsOwnEdge()
    {
        var pyramid = new DemPyramid();
        var a = new TileKey(10, 909, 403);
        pyramid.Add(a, SourceTile(a, 256), 256);
        var t = pyramid.Get(a)!;
        // past the last pixel centre the edge pixel's height, not a neighbour's
        Assert.Equal(t.Heights[1 * DemTile.Stride + DemTile.Size], DemPyramid.Sample(t, 1, 0.5f / 256), 1e-3f);
    }

    [Fact]
    public void TheAntimeridianIsAnEdgeLikeAnyOther()
    {
        var pyramid = new DemPyramid();
        var west = new TileKey(4, 0, 7);
        var east = new TileKey(4, 15, 7);
        pyramid.Add(west, SourceTile(west, 256), 256);
        pyramid.Add(east, SourceTile(east, 256), 256);
        for (float v = 0; v <= 1; v += 1 / 13f)
            Assert.Equal(DemPyramid.Sample(pyramid.Get(east)!, 1, v), DemPyramid.Sample(pyramid.Get(west)!, 0, v));
    }

    [Fact]
    public void AFinerPlaceIsReadFromTheAncestorWhileItsOwnTileIsMissing()
    {
        var pyramid = new DemPyramid();
        var parent = new TileKey(8, 227, 100);
        pyramid.Add(parent, SourceTile(parent, 256), 256);
        var child = new TileKey(12, 227 * 16 + 5, 100 * 16 + 9);
        Assert.Equal(parent, pyramid.Best(child)!.Key);
        double mx = (child.X + 0.5) / 4096, my = (child.Y + 0.5) / 4096;
        // a 256-px tile at z8 is ~600 m a pixel: bilinear over the surface is close, not exact
        Assert.Equal(Surface(mx, my), pyramid.HeightAt(child, 0.5, 0.5), 15f);
        double lon = mx * 360 - 180, lat = TileGeometry.LatitudeOf(my);
        Assert.Equal(pyramid.HeightAt(child, 0.5, 0.5), pyramid.HeightAt(lon, lat, 12), 0.01f);
    }

    [Fact]
    public void MinAndMaxAreTheTilesOwn()
    {
        var pyramid = new DemPyramid();
        var key = new TileKey(10, 909, 403);
        var heights = SourceTile(key, 256);
        pyramid.Add(key, heights, 256);
        var t = pyramid.Get(key)!;
        Assert.Equal(heights.Min(), t.Min);
        Assert.Equal(heights.Max(), t.Max);
    }
}
