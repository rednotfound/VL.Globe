using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Lib.Mathematics;
using Point = NetTopologySuite.Geometries.Point;

namespace VL.Globe.Tests.Gpu;

// IconStyle drawn (docs/DESIGN-DATAVIZ.md 3c, step 5): the picture through the engine's symbol path, read back from the
// GPU's own target - its pixel size times Size, the rotation's direction, the anchor, the offset with y up, overlap, a
// missing picture said, a size by value.
public class IconDrawFacts
{
    static readonly GeometryFactory F = new();
    const double W = StyleByValueDrawFacts.W, H = StyleByValueDrawFacts.H;
    const string Centre = "#14/35.68/139.76/0/0";

    static Point At(double lon, double lat) => F.CreatePoint(new Coordinate(lon, lat));

    // a picture w x h: green, its right half blue when two-coloured
    static SKImage Picture(int w, int h, bool twoColours = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(new SKColor(0, 255, 0));
        if (twoColours) using (var blue = new SKPaint { Color = new SKColor(0, 0, 255) }) surface.Canvas.DrawRect(w / 2f, 0, w / 2f, h, blue);
        return surface.Snapshot();
    }

    static byte[] Draw(GlobeStyle style, string hash = Centre, params Point[] points)
        => StyleByValueDrawFacts.Draw(new GlobeGeometryLayerNode().Update(out _, out _, points.Length > 0 ? points : new[] { At(139.76, 35.68) }, style), hash);

    static bool IsGreen(byte[] px, int i) => px[i + 1] > 150 && px[i] < 90 && px[i + 2] < 90;
    static bool IsBlue(byte[] px, int i) => px[i + 2] > 150 && px[i] < 90 && px[i + 1] < 90;

    // the pixels of a colour: how many, their mean place (x, y down the screen)
    static (int Count, double X, double Y) Of(byte[] px, Func<byte[], int, bool> colour)
    {
        int n = 0; double sx = 0, sy = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (colour(px, i)) { n++; sx += (i / 4) % (int)W; sy += (i / 4) / (int)W; }
        return (n, n == 0 ? 0 : sx / n, n == 0 ? 0 : sy / n);
    }

    [Fact]
    public void ThePictureIsDrawnAtItsPixelSizeTimesSize()
    {
        var picture = Picture(20, 10);
        var one = Of(Draw(GlobeStyleNodes.IconStyle(picture)), IsGreen);
        var two = Of(Draw(GlobeStyleNodes.IconStyle(picture, 2)), IsGreen);
        Assert.InRange(one.Count, 200 * 0.85, 200 * 1.15);
        Assert.InRange(two.Count, 800 * 0.9, 800 * 1.1);
        // centred on the point (the view's centre)
        Assert.InRange(one.X, W / 2 - 1.5, W / 2 + 1);
        Assert.InRange(one.Y, H / 2 - 1.5, H / 2 + 1);
    }

    [Fact]
    public void RotationTurnsClockwiseFromTheScreensUp()
    {
        // green left, blue right; a quarter turn clockwise puts the blue half below the green
        var picture = Picture(20, 20, twoColours: true);
        var px = Draw(GlobeStyleNodes.IconStyle(picture));
        Assert.True(Of(px, IsBlue).X > Of(px, IsGreen).X + 5, "unturned: blue right of green");
        var turned = Draw(GlobeStyleNodes.IconStyle(picture, rotation: 0.25f));
        var (g, b) = (Of(turned, IsGreen), Of(turned, IsBlue));
        Assert.True(b.Y > g.Y + 5, $"a quarter turn: blue (y {b.Y:0.0}) below green (y {g.Y:0.0})");
        Assert.InRange(b.X, g.X - 1.5, g.X + 1.5);
        // and the map's bearing does not turn it
        var bearing = Draw(GlobeStyleNodes.IconStyle(picture), "#14/35.68/139.76/90/0");
        Assert.True(Of(bearing, IsBlue).X > Of(bearing, IsGreen).X + 5, "bearing 90: blue still right of green");
    }

    [Fact]
    public void TheAnchorIsThePointOfThePictureOnThePoint()
    {
        var picture = Picture(20, 10);
        // BottomCenter: the picture above the point, its middle 5 px up
        var bottom = Of(Draw(GlobeStyleNodes.IconStyle(picture, anchor: RectangleAnchor.BottomCenter)), IsGreen);
        Assert.InRange(bottom.Y, H / 2 - 6.5, H / 2 - 4);
        Assert.InRange(bottom.X, W / 2 - 1.5, W / 2 + 1);
        // MiddleLeft: right of the point, its middle 10 px right
        var left = Of(Draw(GlobeStyleNodes.IconStyle(picture, anchor: RectangleAnchor.MiddleLeft)), IsGreen);
        Assert.InRange(left.X, W / 2 + 8.5, W / 2 + 11);
    }

    [Fact]
    public void OffsetMovesByPixelsWithYUpAtAnySize()
    {
        var picture = Picture(10, 10);
        var up = Of(Draw(GlobeStyleNodes.IconStyle(picture, offset: new Vector2(0, 12))), IsGreen);
        Assert.InRange(up.Y, H / 2 - 13.5, H / 2 - 10.5);
        // twice the size, the same 12 px (MapLibre's icon-offset is times icon-size: divided out)
        var big = Of(Draw(GlobeStyleNodes.IconStyle(picture, 2, offset: new Vector2(12, 0))), IsGreen);
        Assert.InRange(big.X, W / 2 + 10.5, W / 2 + 13.5);
    }

    [Fact]
    public void AnIconCoveringAnotherIsHiddenUnlessAllowOverlap()
    {
        // two 20 x 10 pictures about 9 px apart: one shown, or both (their union, about 290 px)
        var picture = Picture(20, 10);
        var points = new[] { At(139.7598, 35.68), At(139.7602, 35.68) };
        int hidden = Of(Draw(GlobeStyleNodes.IconStyle(picture), Centre, points), IsGreen).Count;
        int both = Of(Draw(GlobeStyleNodes.IconStyle(picture, allowOverlap: true), Centre, points), IsGreen).Count;
        Assert.InRange(hidden, 200 * 0.85, 200 * 1.15);
        Assert.InRange(both, 250, 330);
    }

    [Fact]
    public void BetweenTwoLayersTheOneOnTopKeepsItsIcon()
    {
        // the user's choice (2026-12-25), as MapLibre places from the top layer down: green below, blue on top, the same
        // place - the blue shown, the green hidden; with the green allowed to overlap, both. Two layers' point layers are
        // both index 2 in their own styles: the cross-tile index kept them apart only by style (LabelPlacement.Layer.Key)
        var point = new[] { At(139.76, 35.68) };
        GlobeLayer Layer(SKImage picture, bool overlap = false)
            => new GlobeGeometryLayerNode().Update(out _, out _, point, GlobeStyleNodes.IconStyle(picture, allowOverlap: overlap));
        var green = Picture(20, 20);
        using var blueSurface = SKSurface.Create(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Premul));
        blueSurface.Canvas.Clear(new SKColor(0, 0, 255));
        var blue = blueSurface.Snapshot();
        var px = StyleByValueDrawFacts.Draw(Centre, Layer(green), Layer(blue));
        Assert.InRange(Of(px, IsBlue).Count, 256 * 0.85, 256 * 1.15);
        Assert.Equal(0, Of(px, IsGreen).Count);
        var both = StyleByValueDrawFacts.Draw(Centre, Layer(green, overlap: true), Layer(blue));
        Assert.InRange(Of(both, IsGreen).Count, (400 - 256) * 0.8, (400 - 256) * 1.2);   // the ring round the blue
    }

    [Fact]
    public void TheSizeIsInScreenPixelsAtAnyHeightAndTilt()
    {
        var style = GlobeStyleNodes.IconStyle(Picture(20, 20));
        int high = Of(Draw(style, "#12/35.68/139.76/0/0"), IsGreen).Count;
        int low = Of(Draw(style, "#17/35.68/139.76/0/0"), IsGreen).Count;
        int tilted = Of(Draw(style, "#16/35.68/139.76/0/60"), IsGreen).Count;
        Assert.InRange(high, 340, 460);
        Assert.InRange(low, high * 0.95, high * 1.05);
        Assert.InRange(tilted, high * 0.9, high * 1.1);
    }

    [Fact]
    public void WithoutAPictureNoPointIsDrawnAndTheLayerSaysWhy()
    {
        var node = new GlobeGeometryLayerNode();
        var layer = node.Update(out var ok, out var message, new Geometry[] { At(139.76, 35.68) }, GlobeStyleNodes.IconStyle());
        Assert.False(ok);
        Assert.Equal("IconStyle: no image", message);
        var px = StyleByValueDrawFacts.Draw(layer, Centre);
        // nothing at all: no default red circle either
        int coloured = 0;
        for (int i = 0; i < px.Length; i += 4) if (px[i] > 150 && px[i + 1] < 90) coloured++;
        Assert.Equal(0, coloured);
        // FeatureLayer says it too
        new GlobeFeatureLayerNode().Update(out var ok2, out var message2, new IFeature[] { new Feature(At(139.76, 35.68), new AttributesTable()) }, GlobeStyleNodes.IconStyle());
        Assert.False(ok2);
        Assert.Contains("IconStyle: no image", message2);
    }

    [Fact]
    public void StyleByValueSizesIconsByTheirValue()
    {
        // 10 x 10 at size 1 for 0, size 3 for 10: 100 px and 900 px
        var picture = Picture(10, 10);
        var style = new GlobeStyleByValueNode().Update("v", 0, 10, GlobeStyleNodes.IconStyle(picture), GlobeStyleNodes.IconStyle(picture, 3));
        var layer = new GlobeFeatureLayerNode().Update(out var ok, out var message, new IFeature[]
        {
            new Feature(At(139.7585, 35.68), new AttributesTable { { "v", 0 } }),
            new Feature(At(139.7615, 35.68), new AttributesTable { { "v", 10 } }),
        }, style);
        Assert.True(ok, message);
        var px = StyleByValueDrawFacts.Draw(layer, Centre);
        int left = 0, right = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (IsGreen(px, i)) { if ((i / 4) % (int)W < W / 2) left++; else right++; }
        Assert.InRange(left, 80, 125);
        Assert.InRange(right, 810, 990);
    }

    [Fact]
    public void AnIconStyleMadeAgainEveryFrameIsTheSameStyle()
    {
        var picture = Picture(8, 8);
        var a = GlobeStyleNodes.IconStyle(picture, 1.5f, 0.125f, RectangleAnchor.BottomCenter, new Vector2(1, 2), true);
        var b = GlobeStyleNodes.IconStyle(picture, 1.5f, 0.125f, RectangleAnchor.BottomCenter, new Vector2(1, 2), true);
        Assert.Equal(GlobeStyle.Resolve(a), GlobeStyle.Resolve(b));
        Assert.Equal(GlobeStyle.Resolve(a).GetHashCode(), GlobeStyle.Resolve(b).GetHashCode());
        // another picture is another style
        Assert.NotEqual(GlobeStyle.Resolve(a), GlobeStyle.Resolve(GlobeStyleNodes.IconStyle(Picture(8, 8), 1.5f, 0.125f, RectangleAnchor.BottomCenter, new Vector2(1, 2), true)));
    }
}
