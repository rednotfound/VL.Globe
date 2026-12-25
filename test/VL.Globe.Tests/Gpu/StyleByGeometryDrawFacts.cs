using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;
using VL.Lib.Mathematics;
using Point = NetTopologySuite.Geometries.Point;

namespace VL.Globe.Tests.Gpu;

// StyleByGeometry drawn (docs/DESIGN-DATAVIZ.md 3c, step 7, the answers of 2026-12-25): each kind of geometry in its own
// style, an unwired kind not drawn and said, a polygon's outline from its Polygon style, polygons under lines under points,
// a collection part by part, any style in any pin - read back from the GPU's own target.
public class StyleByGeometryDrawFacts
{
    static readonly GeometryFactory F = new();
    const double W = StyleByValueDrawFacts.W, H = StyleByValueDrawFacts.H;
    const string Centre = "#14/35.68/139.76/0/0";
    static readonly Color4 Red = new(1, 0, 0, 1), Green = new(0, 1, 0, 1), Blue = new(0, 0, 1, 1), Grey = new(0.5f, 0.5f, 0.5f, 1);

    // the view spans about 139.7557 to 139.7643 and 35.6765 to 35.6835: a square on the left, a line down the middle,
    // a point on the right
    static readonly Polygon Square = F.CreatePolygon(new[]
    {
        new Coordinate(139.7570, 35.6785), new Coordinate(139.7585, 35.6785), new Coordinate(139.7585, 35.6815),
        new Coordinate(139.7570, 35.6815), new Coordinate(139.7570, 35.6785),
    });
    static readonly LineString Line = F.CreateLineString(new[] { new Coordinate(139.7600, 35.6775), new Coordinate(139.7600, 35.6825) });
    static readonly Point Dot = F.CreatePoint(new Coordinate(139.7620, 35.6800));

    static IFeature Feature(Geometry g, string kind = "", double value = 0)
        => new Feature(g, new AttributesTable { { "kind", kind }, { "value", value } });

    static GlobeStyle Fill(Color4 c) => GlobeStyleNodes.VectorStyle(c, c, 1);
    static GlobeStyle Stroke(Color4 c) => GlobeStyleNodes.VectorStyle(new Color4(0, 0, 0, 0), c, 4);
    static GlobeStyle Marker(Color4 c) => GlobeStyleNodes.MarkerStyle(MarkerShape.Square, 12, c, c);
    static GlobeStyle Mixed => GlobeStyleNodes.StyleByGeometry(Marker(Blue), Stroke(Green), Fill(Red));

    static byte[] Draw(GlobeStyle style, out string message, params IFeature[] features)
    {
        var layer = new GlobeFeatureLayerNode().Update(out _, out message, features, style);
        return StyleByValueDrawFacts.Draw(layer, Centre);
    }

    static byte[] Draw(GlobeStyle style, params IFeature[] features) => Draw(style, out _, features);

    static bool IsRed(byte[] p, int i) => p[i] > 150 && p[i + 1] < 90 && p[i + 2] < 90;
    static bool IsGreen(byte[] p, int i) => p[i + 1] > 150 && p[i] < 90 && p[i + 2] < 90;
    static bool IsBlue(byte[] p, int i) => p[i + 2] > 150 && p[i] < 90 && p[i + 1] < 90;
    static bool IsGrey(byte[] p, int i) => Math.Abs(p[i] - 128) < 30 && Math.Abs(p[i + 1] - 128) < 30 && Math.Abs(p[i + 2] - 128) < 30;
    static bool IsYellow(byte[] p, int i) => p[i] > 150 && p[i + 1] > 150 && p[i + 2] < 90;

    static int Count(byte[] p, Func<byte[], int, bool> colour)
    {
        int n = 0;
        for (int i = 0; i < p.Length; i += 4) if (colour(p, i)) n++;
        return n;
    }

    static double MeanX(byte[] p, Func<byte[], int, bool> colour)
    {
        double s = 0; int n = 0;
        for (int i = 0; i < p.Length; i += 4) if (colour(p, i)) { s += (i / 4) % (int)W; n++; }
        return n == 0 ? double.NaN : s / n;
    }

    [Fact]
    public void EachKindIsDrawnInItsOwnStyleAsItIsAlone()
    {
        var all = Draw(Mixed, out var message, Feature(Square), Feature(Line), Feature(Dot));
        Assert.Equal("", message);
        int red = Count(all, IsRed), green = Count(all, IsGreen), blue = Count(all, IsBlue);
        Assert.True(red > 500 && green > 100 && blue > 80, $"red {red}, green {green}, blue {blue}");
        // each kind puts down the pixels its style puts down alone (VL.Mapsui's measure)
        Assert.InRange(red, Count(Draw(Fill(Red), Feature(Square)), IsRed) * 0.97, Count(Draw(Fill(Red), Feature(Square)), IsRed) * 1.03);
        Assert.InRange(green, Count(Draw(Stroke(Green), Feature(Line)), IsGreen) * 0.97, Count(Draw(Stroke(Green), Feature(Line)), IsGreen) * 1.03);
        Assert.InRange(blue, Count(Draw(Marker(Blue), Feature(Dot)), IsBlue) * 0.97, Count(Draw(Marker(Blue), Feature(Dot)), IsBlue) * 1.03);
        // and in its place: polygon left, line middle, point right
        Assert.True(MeanX(all, IsRed) < MeanX(all, IsGreen) && MeanX(all, IsGreen) < MeanX(all, IsBlue));
    }

    [Fact]
    public void EachShapeIsDrawnOnce()
    {
        // a translucent fill drawn by more than its own style's layers would come out denser: the red channel summed
        // over the view, mixed and alone, is the same
        var half = new Color4(1, 0, 0, 0.5f);
        static long Reds(byte[] p) { long s = 0; for (int i = 0; i < p.Length; i += 4) s += p[i]; return s; }
        var mixed = Reds(Draw(GlobeStyleNodes.StyleByGeometry(Marker(Blue), Stroke(Green), Fill(half)), Feature(Square)));
        var alone = Reds(Draw(Fill(half), Feature(Square)));
        Assert.InRange(mixed, alone * 0.98, alone * 1.02);
    }

    [Fact]
    public void AnUnwiredKindIsNotDrawnAndSaid()
    {
        var px = Draw(GlobeStyleNodes.StyleByGeometry(Marker(Blue), null, Fill(Red)), out var message, Feature(Square), Feature(Line), Feature(Dot));
        Assert.Equal(0, Count(px, IsGreen));
        Assert.True(Count(px, IsRed) > 500 && Count(px, IsBlue) > 80);
        Assert.Equal("1 of 3 not drawn: StyleByGeometry has no Line style", message);
        new GlobeFeatureLayerNode().Update(out var ok, out _, new[] { Feature(Line) }, GlobeStyleNodes.StyleByGeometry());
        Assert.False(ok);
    }

    [Fact]
    public void APolygonsOutlineIsItsPolygonStylesLine()
    {
        // the square filled red, outlined grey by the Polygon style; the Line style's green is for lines only
        var polygon = GlobeStyleNodes.VectorStyle(Red, Grey, 3);
        var px = Draw(GlobeStyleNodes.StyleByGeometry(null, Stroke(Green), polygon), Feature(Square));
        Assert.Equal(0, Count(px, IsGreen));
        Assert.True(Count(px, IsGrey) > 100, $"{Count(px, IsGrey)} grey outline pixels");
    }

    [Fact]
    public void PolygonsLieUnderLinesUnderPoints()
    {
        // a marker and a line on top of a square: both whole over the red
        var big = F.CreatePolygon(new[]
        {
            new Coordinate(139.7570, 35.6780), new Coordinate(139.7630, 35.6780), new Coordinate(139.7630, 35.6820),
            new Coordinate(139.7570, 35.6820), new Coordinate(139.7570, 35.6780),
        });
        var over = Draw(Mixed, Feature(Dot), Feature(Line), Feature(big));
        // (under the square they would be none; the marker's edge pixels blend with the red instead of the dark sea)
        Assert.InRange(Count(over, IsBlue), Count(Draw(Marker(Blue), Feature(Dot)), IsBlue) * 0.85, double.MaxValue);
        Assert.InRange(Count(over, IsGreen), Count(Draw(Stroke(Green), Feature(Line)), IsGreen) * 0.95, double.MaxValue);
    }

    [Fact]
    public void ACollectionIsDrawnPartByPart()
    {
        var collection = F.CreateGeometryCollection(new Geometry[] { Square, Line, Dot });
        var px = Draw(Mixed, out var message, Feature(collection));
        Assert.Equal("", message);
        Assert.True(Count(px, IsRed) > 500 && Count(px, IsGreen) > 100 && Count(px, IsBlue) > 80,
            $"red {Count(px, IsRed)}, green {Count(px, IsGreen)}, blue {Count(px, IsBlue)}");
        // a multi-geometry is one kind
        var multi = F.CreateMultiPoint(new[] { Dot, F.CreatePoint(new Coordinate(139.7620, 35.6790)) });
        Assert.True(Count(Draw(Mixed, Feature(multi)), IsBlue) > 160);
    }

    [Fact]
    public void AnyStyleGoesIntoAPin()
    {
        // polygons by value (yellow at 0 to red at 1), points labelled, lines dashed
        var byValue = new GlobeStyleByValueNode().Update("value", 0, 1, Fill(new Color4(1, 1, 0, 1)), Fill(Red));
        var label = GlobeStyleNodes.LabelStyle(Marker(Blue), "kind", 14, Green, new Color4(0, 0, 0, 0), 0);
        var style = GlobeStyleNodes.StyleByGeometry(label, Stroke(Grey), byValue);
        var low = Draw(style, Feature(Square, value: 0), Feature(Dot, "Tokyo"));
        var high = Draw(style, Feature(Square, value: 1), Feature(Dot, "Tokyo"));
        Assert.True(Count(low, IsYellow) > 500 && Count(low, IsRed) < 50, $"yellow {Count(low, IsYellow)}");
        Assert.True(Count(high, IsRed) > 500);
        Assert.True(Count(low, IsGreen) > 40, $"the point's label: {Count(low, IsGreen)} green pixels");
        // a LabelStyle round StyleByGeometry labels every kind
        var round = GlobeStyleNodes.LabelStyle(GlobeStyleNodes.StyleByGeometry(Marker(Blue), null, Fill(Grey)), "kind", 14, Green, new Color4(0, 0, 0, 0), 0);
        var named = Draw(round, Feature(Square, "Park"), Feature(Dot, "Tokyo"));
        Assert.True(Count(named, IsGreen) > 2 * Count(Draw(round, Feature(Dot, "Tokyo")), IsGreen) * 0.6, "both named");
    }

    [Fact]
    public void StyleByCategoryColoursEachKindsFill()
    {
        var category = new GlobeStyleByCategoryNode().Update("kind", new[] { "a", "b" }, new[] { new Color4(1, 1, 0, 1), Red }, Mixed);
        var px = Draw(category, out var message, Feature(Square, "b"), Feature(Dot, "a"), Feature(Line, "x"));
        Assert.Equal("", message);
        Assert.True(Count(px, IsRed) > 500, "the square in b's red");
        // the marker filled with a's yellow, on the right
        Assert.True(Count(px, IsYellow) > 40, $"{Count(px, IsYellow)} yellow");
        Assert.InRange(MeanX(px, IsYellow), W / 2 + 20, W);
    }

    [Fact]
    public void StyleByValueBetweenStyleByGeometrySaysItCannot()
    {
        var byValue = new GlobeStyleByValueNode().Update("value", 0, 1, Mixed, Mixed);
        new GlobeFeatureLayerNode().Update(out var ok, out var message, new[] { Feature(Square) }, byValue);
        Assert.False(ok);
        Assert.Contains("StyleByValue: a StyleByGeometry cannot be interpolated", message);
    }

    [Fact]
    public void GeometryDrawsItWithoutAttributes()
    {
        var layer = new GlobeGeometryLayerNode().Update(out var ok, out var message, new Geometry[] { Square, Line, Dot },
            GlobeStyleNodes.StyleByGeometry(Marker(Blue), null, Fill(Red)));
        Assert.False(ok);
        Assert.Equal("1 of 3 not drawn: StyleByGeometry has no Line style", message);
        var px = StyleByValueDrawFacts.Draw(layer, Centre);
        Assert.True(Count(px, IsRed) > 500 && Count(px, IsBlue) > 80 && Count(px, IsGreen) == 0);
    }

    [Fact]
    public void AStyleByGeometryMadeAgainEveryFrameIsTheSameStyle()
    {
        Assert.Equal(GlobeStyle.Resolve(Mixed), GlobeStyle.Resolve(Mixed));
        Assert.Equal(GlobeStyle.Resolve(Mixed).GetHashCode(), GlobeStyle.Resolve(Mixed).GetHashCode());
        Assert.NotEqual(GlobeStyle.Resolve(Mixed), GlobeStyle.Resolve(GlobeStyleNodes.StyleByGeometry(Marker(Blue), Stroke(Green), Fill(Blue))));
    }
}
