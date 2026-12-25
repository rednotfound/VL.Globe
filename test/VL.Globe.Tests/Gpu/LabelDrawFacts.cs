using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Globe.Engine.Symbols;
using VL.Lib.Mathematics;
using Point = NetTopologySuite.Geometries.Point;

namespace VL.Globe.Tests.Gpu;

// LabelStyle drawn (docs/DESIGN-DATAVIZ.md 3c, step 6): text in the machine's own fonts through the engine's symbol path,
// read back from the GPU's own target - at a point, in Chinese, by its anchor and offset, overlap, along a line, inside a
// polygon, with an icon shown or hidden together.
public class LabelDrawFacts
{
    static readonly GeometryFactory F = new();
    const double W = StyleByValueDrawFacts.W, H = StyleByValueDrawFacts.H;
    const string Centre = "#14/35.68/139.76/0/0";
    static readonly Color4 Green = new(0, 1, 0, 1), NoHalo = new(0, 0, 0, 0);

    static Point At(double lon, double lat) => F.CreatePoint(new Coordinate(lon, lat));
    static IFeature Named(Geometry g, string? name) => new Feature(g, name is null ? new AttributesTable() : new AttributesTable { { "name", name } });

    static GlobeStyle Green14(GlobeStyle? under = null, RectangleAnchor anchor = RectangleAnchor.Center, Vector2 offset = default, bool overlap = false)
        => GlobeStyleNodes.LabelStyle(under, "name", 14, Green, NoHalo, 0, anchor, offset, overlap);

    static byte[] Draw(GlobeStyle style, params IFeature[] features)
    {
        var layer = new GlobeFeatureLayerNode().Update(out var ok, out var message, features, style);
        Assert.True(ok, message);
        return StyleByValueDrawFacts.Draw(layer, Centre);
    }

    static bool IsGreen(byte[] px, int i) => px[i + 1] > 150 && px[i] < 90 && px[i + 2] < 90;
    static bool IsBlue(byte[] px, int i) => px[i + 2] > 150 && px[i] < 90 && px[i + 1] < 90;

    // the pixels of a colour: how many, their mean place, and their extent (x, y down the screen)
    static (int Count, double X, double Y, int Width, int Height) Of(byte[] px, Func<byte[], int, bool> colour)
    {
        int n = 0, x1 = int.MaxValue, y1 = int.MaxValue, x2 = -1, y2 = -1; double sx = 0, sy = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (!colour(px, i)) continue;
            int x = (i / 4) % (int)W, y = (i / 4) / (int)W;
            n++; sx += x; sy += y;
            x1 = Math.Min(x1, x); x2 = Math.Max(x2, x); y1 = Math.Min(y1, y); y2 = Math.Max(y2, y);
        }
        return (n, n == 0 ? 0 : sx / n, n == 0 ? 0 : sy / n, n == 0 ? 0 : x2 - x1 + 1, n == 0 ? 0 : y2 - y1 + 1);
    }

    [Theory]
    // the server fonts' measure (MapLibre's fixture, Open Sans Semibold): top = height above the baseline - 26
    [InlineData('A', -8, 18)]
    [InlineData('x', -13, 13)]
    [InlineData('g', -12, 20)]
    public void LocalGlyphsAreMeasuredAsTheServersAre(char c, int top, int height)
    {
        var g = LocalGlyphs.Draw(c)!;
        Assert.InRange(g.Top, top - 3, top + 3);
        Assert.InRange(g.Height, height - 4, height + 4);
        Assert.Equal((g.Width + 6) * (g.Height + 6), g.Bitmap.Length);
        // a distance field: inside the letter above the edge value (192 at cutoff 0.25), the border below it
        Assert.Contains(g.Bitmap, b => b > 200);
        Assert.True(g.Bitmap[0] < 100, $"the corner of the border: {g.Bitmap[0]}");
    }

    [Fact]
    public void ALabelIsDrawnAtItsPoint()
    {
        var label = Of(Draw(Green14(), Named(At(139.76, 35.68), "Tokyo")), IsGreen);
        Assert.True(label.Count > 60, $"{label.Count} green pixels");
        Assert.InRange(label.X, W / 2 - 4, W / 2 + 4);
        Assert.InRange(label.Y, H / 2 - 4, H / 2 + 4);
        // about 5 letters of 14 px: wider than high
        Assert.InRange(label.Width, 30, 60);
        Assert.InRange(label.Height, 9, 18);
    }

    [Fact]
    public void ChineseIsDrawnFromTheSystemsFonts()
    {
        var label = Of(Draw(Green14(), Named(At(139.76, 35.68), "東京駅")), IsGreen);
        Assert.True(label.Count > 60, $"{label.Count} green pixels");
        Assert.InRange(label.Width, 35, 50);   // three ideographs of 14 px
    }

    [Fact]
    public void AnchorAndOffsetPlaceTheTextYUp()
    {
        var below = Of(Draw(Green14(anchor: RectangleAnchor.TopCenter), Named(At(139.76, 35.68), "Tokyo")), IsGreen);
        Assert.True(below.Y > H / 2 + 4, $"TopCenter: mean y {below.Y:0.0}, below the point {H / 2}");
        var up = Of(Draw(Green14(offset: new Vector2(0, 20)), Named(At(139.76, 35.68), "Tokyo")), IsGreen);
        Assert.InRange(up.Y, H / 2 - 24, H / 2 - 16);
    }

    [Fact]
    public void ALabelCoveringAnotherIsHiddenUnlessAllowOverlap()
    {
        // two labels 4 px apart: one, or both
        var features = new[] { Named(At(139.7598, 35.68), "Tokyo"), Named(At(139.7600, 35.68), "Tokyo") };
        int one = Of(Draw(Green14(), features), IsGreen).Count;
        int single = Of(Draw(Green14(), features[0]), IsGreen).Count;
        int both = Of(Draw(Green14(overlap: true), features), IsGreen).Count;
        Assert.InRange(one, single * 0.85, single * 1.15);
        Assert.True(both > single * 1.3, $"both shown: {both} against one label's {single}");
    }

    [Fact]
    public void ALineIsLabelledAlongIt()
    {
        // a north-south line: the text runs down it, taller than wide
        var line = F.CreateLineString(new[] { new Coordinate(139.76, 35.674), new Coordinate(139.76, 35.686) });
        var style = Green14(GlobeStyleNodes.VectorStyle(lineColor: new Color4(0.5f, 0.5f, 0.5f, 1), lineWidth: 1));
        var label = Of(Draw(style, Named(line, "Chuo Dori")), IsGreen);
        Assert.True(label.Count > 60, $"{label.Count} green pixels");
        Assert.True(label.Height > label.Width * 2, $"along the line: {label.Width} wide, {label.Height} high");
    }

    [Fact]
    public void APolygonIsLabelledInside()
    {
        // an L in the 200 x 150 view: a thin arm along the bottom, a wide one up the left - its pole of inaccessibility is in
        // the wide arm, left of and above the view's centre (the arms' corner box is centred on it)
        var l = F.CreatePolygon(new[]
        {
            new Coordinate(139.757, 35.6785), new Coordinate(139.763, 35.6785), new Coordinate(139.763, 35.6795),
            new Coordinate(139.759, 35.6795), new Coordinate(139.759, 35.6825), new Coordinate(139.757, 35.6825), new Coordinate(139.757, 35.6785),
        });
        var style = Green14(GlobeStyleNodes.VectorStyle(new Color4(0.3f, 0.3f, 0.3f, 1), new Color4(0.3f, 0.3f, 0.3f, 1), 1));
        var label = Of(Draw(style, Named(l, "L")), IsGreen);
        Assert.True(label.Count > 10, $"{label.Count} green pixels");
        Assert.InRange(label.X, W / 2 - 60, W / 2 - 35);   // the wide arm: 139.757 to 139.759, 70 to 23 px left of the centre
        Assert.True(label.Y < H / 2 - 10, $"mean y {label.Y:0.0}: up the wide arm");
    }

    [Fact]
    public void AnIconAndItsLabelShowOrHideTogether()
    {
        // two points 14 px apart, 8 x 8 blue icons (they do not touch) with labels that do: the second icon goes with its label
        using var surface = SKSurface.Create(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(new SKColor(0, 0, 255));
        var icon = GlobeStyleNodes.IconStyle(surface.Snapshot());
        var features = new[] { Named(At(139.7597, 35.68), "Tokyo"), Named(At(139.7603, 35.68), "Tokyo") };
        var px = Draw(Green14(icon, RectangleAnchor.TopCenter, new Vector2(0, -6)), features);
        Assert.InRange(Of(px, IsBlue).Count, 64 * 0.8, 64 * 1.2);
        // without labels both icons show
        var alone = StyleByValueDrawFacts.Draw(new GlobeFeatureLayerNode().Update(out _, out _, features, icon), Centre);
        Assert.InRange(Of(alone, IsBlue).Count, 128 * 0.8, 128 * 1.2);
    }

    [Fact]
    public void WhatALabelLacksIsSaidOrLeftOut()
    {
        // a feature without the attribute is drawn, unlabelled
        var px = Draw(Green14(GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 10, new Color4(0, 0, 1, 1))), Named(At(139.76, 35.68), null));
        Assert.Equal(0, Of(px, IsGreen).Count);
        Assert.InRange(Of(px, IsBlue).Count, 80, 120);
        // no attribute named, and Geometry, which has no attributes
        new GlobeFeatureLayerNode().Update(out var ok, out var message, new[] { Named(At(139.76, 35.68), "a") }, GlobeStyleNodes.LabelStyle());
        Assert.False(ok);
        Assert.Contains("LabelStyle: no attribute", message);
        new GlobeGeometryLayerNode().Update(out var ok2, out var message2, new Geometry[] { At(139.76, 35.68) }, Green14());
        Assert.False(ok2);
        Assert.Contains("use FeatureLayer", message2);
    }

    [Fact]
    public void ALabelStyleMadeAgainEveryFrameIsTheSameStyle()
    {
        var under = GlobeStyleNodes.MarkerStyle(MarkerShape.Star, 12);
        var a = GlobeStyleNodes.LabelStyle(under, "name", 12, Green, NoHalo, 1, RectangleAnchor.TopCenter, new Vector2(0, -8), true);
        var b = GlobeStyleNodes.LabelStyle(GlobeStyleNodes.MarkerStyle(MarkerShape.Star, 12), "name", 12, Green, NoHalo, 1, RectangleAnchor.TopCenter, new Vector2(0, -8), true);
        Assert.Equal(GlobeStyle.Resolve(a), GlobeStyle.Resolve(b));
        Assert.Equal(GlobeStyle.Resolve(a).GetHashCode(), GlobeStyle.Resolve(b).GetHashCode());
        Assert.NotEqual(GlobeStyle.Resolve(a), GlobeStyle.Resolve(GlobeStyleNodes.LabelStyle(under, "other", 12, Green, NoHalo, 1, RectangleAnchor.TopCenter, new Vector2(0, -8), true)));
    }
}
