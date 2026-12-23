using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;
using Point = NetTopologySuite.Geometries.Point;

namespace VL.Globe.Tests.Gpu;

// MarkerStyle drawn (docs/DESIGN-DATAVIZ.md 3c, step 4): each shape's distance function in GlobeCircle.sdsl, read back
// from the GPU's own target - areas, the rotation's direction, the outline, a size in screen pixels at any height and
// tilt, and a size by value.
public class MarkerDrawFacts
{
    static readonly GeometryFactory F = new();
    const double W = StyleByValueDrawFacts.W, H = StyleByValueDrawFacts.H;
    static readonly Color4 Green = new(0, 1, 0, 1), White = new(1, 1, 1, 1);
    const string Centre = "#14/35.68/139.76/0/0";

    static Point At(double lon, double lat) => F.CreatePoint(new Coordinate(lon, lat));

    static byte[] Draw(GlobeStyle style, string hash = Centre, params Point[] points)
        => StyleByValueDrawFacts.Draw(new GlobeGeometryLayerNode().Update(out _, out _, points.Length > 0 ? points : new[] { At(139.76, 35.68) }, style), hash);

    static bool IsGreen(byte[] px, int i) => px[i + 1] > 150 && px[i] < 90 && px[i + 2] < 90;
    static bool IsWhite(byte[] px, int i) => px[i] > 200 && px[i + 1] > 200 && px[i + 2] > 200;

    // the green pixels: how many, and their mean place (x, y down the screen)
    static (int Count, double X, double Y) GreenOf(byte[] px)
    {
        int n = 0; double sx = 0, sy = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (IsGreen(px, i)) { n++; sx += (i / 4) % (int)W; sy += (i / 4) / (int)W; }
        return (n, n == 0 ? 0 : sx / n, n == 0 ? 0 : sy / n);
    }

    [Theory]
    // size 40: r 20. Circle pi r^2; square (2r)^2; triangle sqrt3/4 (2r)^2; diamond 2 r^2; cross and X two arms 2r x r/2
    // less their middle; the star between the triangle and the circle
    [InlineData(MarkerShape.Circle, 1257)]
    [InlineData(MarkerShape.Square, 1600)]
    [InlineData(MarkerShape.Triangle, 693)]
    [InlineData(MarkerShape.Diamond, 800)]
    [InlineData(MarkerShape.Cross, 700)]
    [InlineData(MarkerShape.X, 700)]
    public void EachShapeCoversItsArea(MarkerShape shape, int area)
    {
        var (n, x, y) = GreenOf(Draw(GlobeStyleNodes.MarkerStyle(shape, 40, Green)));
        Assert.InRange(n, area * 0.9, area * 1.1);
        // centred on the point (the view's centre)
        Assert.InRange(x, W / 2 - 2, W / 2 + 1);
        if (shape != MarkerShape.Triangle) Assert.InRange(y, H / 2 - 2, H / 2 + 1);
    }

    [Fact]
    public void AStarHasFivePointsBetweenATriangleAndACircle()
    {
        var (n, _, _) = GreenOf(Draw(GlobeStyleNodes.MarkerStyle(MarkerShape.Star, 40, Green)));
        Assert.InRange(n, 300, 900);
    }

    [Fact]
    public void RotationTurnsClockwiseFromTheScreensUp()
    {
        // a triangle points up: its wide base, so most of its pixels, below the point; turned a quarter clockwise it points
        // right, most pixels left of the point
        var up = GreenOf(Draw(GlobeStyleNodes.MarkerStyle(MarkerShape.Triangle, 40, Green)));
        var right = GreenOf(Draw(GlobeStyleNodes.MarkerStyle(MarkerShape.Triangle, 40, Green, rotation: 0.25f)));
        Assert.True(up.Y > H / 2 + 1.5, $"unturned: mean y {up.Y:0.0}, below the centre {H / 2}");
        Assert.InRange(up.X, W / 2 - 1.5, W / 2 + 0.5);
        Assert.True(right.X < W / 2 - 2, $"a quarter turn: mean x {right.X:0.0}, left of the centre {W / 2}");
        Assert.InRange(right.Y, H / 2 - 1.5, H / 2 + 0.5);
        // and the map's bearing does not turn it (from the screen's up, the user's choice)
        var bearing = GreenOf(Draw(GlobeStyleNodes.MarkerStyle(MarkerShape.Triangle, 40, Green), "#14/35.68/139.76/90/0"));
        Assert.True(bearing.Y > H / 2 + 1.5, $"bearing 90: mean y {bearing.Y:0.0}, still pointing up");
    }

    [Fact]
    public void TheOutlineGoesAroundTheShape()
    {
        var px = Draw(GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 20, Green, White, outlineWidth: 3));
        int green = 0, white = 0;
        for (int i = 0; i < px.Length; i += 4) { if (IsGreen(px, i)) green++; else if (IsWhite(px, i)) white++; }
        // the fill keeps its 20 x 20; the outline a band 3 px wide outside it, corners rounded: 4 x 20 x 3 + pi 3^2
        Assert.InRange(green, 360, 440);
        Assert.InRange(white, 268 * 0.75, 268 * 1.2);
    }

    [Fact]
    public void TheSizeIsInScreenPixelsAtAnyHeightAndTilt()
    {
        var style = GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 20, Green);
        int high = GreenOf(Draw(style, "#12/35.68/139.76/0/0")).Count;
        int low = GreenOf(Draw(style, "#17/35.68/139.76/0/0")).Count;
        int tilted = GreenOf(Draw(style, "#16/35.68/139.76/0/60")).Count;
        Assert.InRange(high, 360, 440);
        Assert.InRange(low, high * 0.95, high * 1.05);
        Assert.InRange(tilted, high * 0.9, high * 1.1);
    }

    [Fact]
    public void StyleByValueSizesMarkersByTheirValue()
    {
        // a proportional symbol: 10 px at 0, 30 px at 10
        var style = new GlobeStyleByValueNode().Update("v", 0, 10,
            GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 10, Green), GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 30, Green));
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
        Assert.InRange(left, 80, 120);
        Assert.InRange(right, 810, 990);
    }
    [Fact]
    public void AMarkerStyleAloneStylesThePointsAndLeavesLinesAndPolygonsInVectorStylesDefaults()
    {
        var style = GlobeStyle.Resolve(GlobeStyleNodes.MarkerStyle(MarkerShape.Star, 12, Green));
        var plain = (GlobeVectorStyle)GlobeStyleNodes.VectorStyle();
        Assert.Equal(plain.FillColor, style.FillColor);
        Assert.Equal(plain.LineColor, style.LineColor);
        Assert.Equal(plain.LineWidth, style.LineWidth);
        Assert.Equal(MarkerShape.Star, style.Marker!.Shape);
        // the point layer: the marker's paint, its shape in the layer's metadata, its size kept on screen
        using var doc = System.Text.Json.JsonDocument.Parse(Engine.Styling.GeometryStyle.Json(new Geometry[] { At(139.76, 35.68) }, style));
        var point = doc.RootElement.GetProperty("layers").EnumerateArray().Single(l => l.GetProperty("id").GetString() == "point");
        Assert.Equal("star", point.GetProperty("metadata").GetProperty("vl-globe:marker").GetString());
        Assert.Equal(6, point.GetProperty("paint").GetProperty("circle-radius").GetDouble());
        Assert.Equal("viewport", point.GetProperty("paint").GetProperty("circle-pitch-scale").GetString());
    }

    [Fact]
    public void AMarkerStyleMadeAgainEveryFrameIsTheSameStyle()
    {
        // VL evaluates the static node every frame: a new record each time must compare equal, or the layer rebuilds
        var a = GlobeStyleNodes.MarkerStyle(MarkerShape.Cross, 14, Green, White, 2, 0.125f);
        var b = GlobeStyleNodes.MarkerStyle(MarkerShape.Cross, 14, Green, White, 2, 0.125f);
        Assert.Equal(a, b);
        Assert.Equal(GlobeStyle.Resolve(a), GlobeStyle.Resolve(b));
        Assert.Equal(GlobeStyle.Resolve(a).GetHashCode(), GlobeStyle.Resolve(b).GetHashCode());
        Assert.NotEqual(GlobeStyle.Resolve(a), GlobeStyle.Resolve(GlobeStyleNodes.MarkerStyle(MarkerShape.Cross, 15, Green, White, 2, 0.125f)));
    }
}
