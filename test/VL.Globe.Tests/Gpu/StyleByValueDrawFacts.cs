using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;
using VL.Globe.Tests.MapLibre;

namespace VL.Globe.Tests.Gpu;

// Style by value drawn (docs/DESIGN-GIS-1.md section 5): the looks FeatureLayer computes reach the screen through the
// GPU path, read back from the GPU's own target - a CPU check of the looks (StyleByValueFacts) cannot see a paint
// property the shader ignores.
public class StyleByValueDrawFacts
{
    static readonly GeometryFactory F = new();
    internal const double W = 200, H = 150, FovY = Math.PI / 4;

    static Geometry Box(double w, double s, double e, double n) =>
        F.CreatePolygon(new[] { new Coordinate(w, s), new Coordinate(e, s), new Coordinate(e, n), new Coordinate(w, n), new Coordinate(w, s) });

    // the layer drawn by the globe's path at the view of the hash, read back (RGBA)
    internal static byte[] Draw(GlobeLayer layer, string hash) => Draw(hash, layer);

    // several layers, drawn in this order (the last on top), each its own style as GlobeNode makes them
    internal static byte[] Draw(string hash, params GlobeLayer[] layers)
    {
        var v = new GlobeView { MinHeight = 1, Width = W, Height_px = H, FovY = FovY, TiltByZoomLimit = false };
        v.ProjX = 1 / Math.Tan(FovY / 2) / (W / H); v.ProjY = 1 / Math.Tan(FovY / 2);
        Assert.True(v.TryApplyHash(hash));
        var (eye, forward, up) = v.Pose();
        var (near, far) = v.ClipPlanes();
        var view = GlobeView.ViewRotation(forward, up);
        var projection = Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), near, far);
        var vp = v.ViewMatrix() * projection;
        var tiles = new TileSelector { MaxZoom = 19 }.Select(eye.ToVector3(), new BoundingFrustum(ref vp), FovY, H, 1f);

        var services = layers.Select(layer => new VectorTileService("shapes", System.Text.Encoding.UTF8.GetBytes(
            Engine.Styling.GeometryStyle.Json(layer.Geometries, layer.Style, layer.Looks))) { Images = GlobeNode.IconImages(layer.Style), LocalGlyphs = true }).ToArray();
        try
        {
        foreach (var service in services) service.Start();
        using var gpu = new GpuVectorTiles();
        // the distance to the view's centre and the zoom there, as GlobeNode passes them (GL JS's cameraToCenterDistance):
        // with the eye's height a tilted view drew its symbols three quarters of their size at the centre (2026-12-25)
        double height = v.HeightScene;
        double zoom = GlobeView.ZoomOf(height * 2 * Math.Tan(FovY / 2) / H * 6378137, v.Latitude) - 1;
        var wanted = tiles.ToHashSet();
        var until = DateTime.UtcNow.AddSeconds(30);
        int frame = 0, still = 0, lastBuilt = -1;
        while (DateTime.UtcNow < until && still < 10)
        {
            GpuFixtureRenderer.Locked(() => { gpu.Update(GpuFixtureRenderer.Device, tiles, wanted, services, 1f, eye, zoom, ++frame, height); return 0; });
            if (services.All(service => service.Document != null) && gpu.Building == 0 && gpu.TilesBuilt == lastBuilt) still++; else still = 0;
            lastBuilt = gpu.TilesBuilt;
            Thread.Sleep(30);
        }
        return GpuFixtureRenderer.RenderGlobe(gpu.Frame!, view, projection, (int)W, (int)H, false, tiles);
        }
        finally { foreach (var service in services) service.Dispose(); }
    }

    static (byte r, byte g, byte b) At(byte[] px, double x, double y)
    {
        int i = ((int)y * (int)W + (int)x) * 4;
        return (px[i], px[i + 1], px[i + 2]);
    }

    [Fact]
    public void EachFeatureIsDrawnInTheColourItsValueGives()
    {
        // two squares either side of the centre, 0 and 10 on a ramp from blue to red; a third, without the value, not drawn
        var blue = new Color4(0, 0, 1, 1); var red = new Color4(1, 0, 0, 1);
        var style = new GlobeStyleByValueNode().Update("v", 0, 10, colors: new[] { blue, red });
        var layer = new GlobeFeatureLayerNode().Update(out _, out _, new IFeature[]
        {
            new Feature(Box(139.7580, 35.6795, 139.7595, 35.6805), new AttributesTable { { "v", 0 } }),
            new Feature(Box(139.7605, 35.6795, 139.7620, 35.6805), new AttributesTable { { "v", 10 } }),
            new Feature(Box(139.7595, 35.6807, 139.7605, 35.6815), new AttributesTable()),
        }, style);
        var px = Draw(layer, "#14/35.68/139.76/0/0");
        var left = At(px, W / 2 - 29, H / 2); var right = At(px, W / 2 + 29, H / 2);
        Assert.True(left.b > 200 && left.r < 40, $"left {left}: blue");
        Assert.True(right.r > 200 && right.b < 40, $"right {right}: red");
        // the one without a value: north of the centre, nothing drawn
        var above = At(px, W / 2, H / 2 - 14);
        Assert.True(Math.Abs(above.r - above.b) < 10, $"above {above}: the background's grey, nothing drawn");
        // the outline in the fill's colour when no style is wired (it was the default style's red)
        var edge = At(px, W / 2 - 29, H / 2 - 12.5);
        Assert.True(edge.r < 40, $"left square's outline {edge}: not red");
    }

    [Fact]
    public void EachClassIsDrawnInItsOwnColour()
    {
        // Classify's breaks into StyleByValue: three squares in three classes of uneven width, each in its class's
        // colour from Palette, no blend between them (the values 2, 50 and 910 sit far from the class edges' colours)
        var breaks = new GlobeClassifyNode().Update(new double[] { 1, 2, 3, 40, 50, 60, 900, 910, 920 }, out _, out _, out _, out _,
            ClassifyMethod.NaturalBreaks, 3);
        var colors = GlobeStyleNodes.Palette(PaletteScheme.Viridis, 3);
        var style = new GlobeStyleByValueNode().Update("v", colors: colors, breaks: breaks);
        var layer = new GlobeFeatureLayerNode().Update(out bool ok, out _, new IFeature[]
        {
            new Feature(Box(139.7572, 35.6795, 139.7584, 35.6805), new AttributesTable { { "v", 2 } }),
            new Feature(Box(139.7594, 35.6795, 139.7606, 35.6805), new AttributesTable { { "v", 50 } }),
            new Feature(Box(139.7616, 35.6795, 139.7628, 35.6805), new AttributesTable { { "v", 910 } }),
        }, style);
        Assert.True(ok);
        Assert.Equal(new double[] { 1, 40, 900, 920 }, breaks);
        Assert.Equal(colors, layer.Looks!.Select(l => l.Fill));
        var px = Draw(layer, "#14/35.68/139.76/0/0");
        for (int i = 0; i < 3; i++)
        {
            var c = At(px, W / 2 + (i - 1) * 51, H / 2);
            var want = colors[i];
            Assert.True(Math.Abs(c.r - want.R * 255) < 6 && Math.Abs(c.g - want.G * 255) < 6 && Math.Abs(c.b - want.B * 255) < 6,
                $"square {i}: {c}, class colour {want}");
        }
    }

    [Fact]
    public void AnExtrudedPolygonStandsUp()
    {
        // seen tilted from the south: the flat square and the same square 300 m high; the tall one covers more of the screen
        var footprint = Box(139.7595, 35.6795, 139.7605, 35.6805);
        var green = new GlobeVectorStyle(new Color4(0, 1, 0, 1), new Color4(0, 1, 0, 1), 1);
        IFeature Feature(double h) => new Feature(footprint, new AttributesTable { { "h", h } });
        var flat = Draw(new GlobeFeatureLayerNode().Update(out _, out _, new[] { Feature(0) }, green), "#15/35.6795/139.76/0/50");
        var tall = Draw(new GlobeFeatureLayerNode().Update(out _, out _, new[] { Feature(300) }, new GlobeExtrusionNode().Update(green, "h")), "#15/35.6795/139.76/0/50");
        static int Greenish(byte[] px) { int n = 0; for (int i = 0; i < px.Length; i += 4) if (px[i + 1] > 60 && px[i + 1] > px[i] + 30 && px[i + 1] > px[i + 2] + 30) n++; return n; }
        int f = Greenish(flat), t = Greenish(tall);
        Assert.True(f > 20, $"flat: {f} green pixels");
        Assert.True(t > 2 * f, $"tall {t} against flat {f}: it stands up");
    }
}
