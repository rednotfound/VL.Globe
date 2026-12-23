using System.Text.Json;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Stride.Core.Mathematics;

namespace VL.Globe.Tests.Styling;

// VectorStyle's Line Dash, Line Cap and Line Join (docs/DESIGN-DATAVIZ.md 3c, step 3): VL.Mapsui's pins and defaults
// (Butt ends, Round corners), written into the shapes' style as MapLibre's line-dasharray, line-cap and line-join.
public class LineLookFacts
{
    static readonly GeometryFactory F = new();
    static readonly LineString Line = F.CreateLineString(new[] { new Coordinate(139.74, 35.68), new Coordinate(139.78, 35.685) });

    static JsonElement LineLayer(GlobeVectorStyle style, IReadOnlyList<FeatureLook>? looks = null)
    {
        using var doc = JsonDocument.Parse(GeometryStyle.Json(new Geometry[] { Line }, style, looks));
        return doc.RootElement.GetProperty("layers").EnumerateArray().First(l => l.GetProperty("id").GetString() == "line").Clone();
    }

    [Fact]
    public void UnconnectedTheLineIsSolidWithButtEndsAndRoundCorners()
    {
        var style = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle());
        Assert.Empty(style.LineDash);
        Assert.Equal(SKStrokeCap.Butt, style.LineCap);
        Assert.Equal(SKStrokeJoin.Round, style.LineJoin);
        var line = LineLayer(style);
        Assert.False(line.GetProperty("paint").TryGetProperty("line-dasharray", out _));
        Assert.Equal("butt", line.GetProperty("layout").GetProperty("line-cap").GetString());
        Assert.Equal("round", line.GetProperty("layout").GetProperty("line-join").GetString());
    }

    [Fact]
    public void ThePinsBecomeMapLibresLineProperties()
    {
        var style = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: new[] { 2f, 1f }, lineCap: SKStrokeCap.Round, lineJoin: SKStrokeJoin.Miter));
        var line = LineLayer(style);
        Assert.Equal(new[] { 2.0, 1.0 }, line.GetProperty("paint").GetProperty("line-dasharray").EnumerateArray().Select(e => e.GetDouble()));
        Assert.Equal("round", line.GetProperty("layout").GetProperty("line-cap").GetString());
        Assert.Equal("miter", line.GetProperty("layout").GetProperty("line-join").GetString());
        // and the style parses strictly, so the GPU takes it
        using var doc = JsonDocument.Parse(GeometryStyle.Json(new Geometry[] { Line }, style));
        Assert.Empty(MapStyleDocument.Parse(doc.RootElement.Clone(), lenient: false).Skipped);
    }

    [Theory]
    [InlineData(new float[] { 0, 0 })]
    [InlineData(new float[] { 2, -1 })]
    [InlineData(new float[] { float.NaN, 1 })]
    public void APatternWithNothingToDrawIsASolidLine(float[] dash)
        => Assert.Empty(((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: dash)).LineDash);

    // VectorStyle is a static node: a new style with a new array every frame. A layer's signature hashes the style, so
    // compared by reference the layer would be rebuilt every frame.
    [Fact]
    public void TheSameInputsMakeAnEqualStyleEveryFrame()
    {
        var a = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: new[] { 2f, 1f }));
        var b = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: new List<float> { 2f, 1f }));
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: new[] { 2f, 2f })));
        Assert.NotEqual(a, a with { LineCap = SKStrokeCap.Square });
    }

    [Fact]
    public void DataDrivenStylesKeepTheLinesLook()
    {
        var basis = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: new[] { 3f, 1f }, lineCap: SKStrokeCap.Square, lineJoin: SKStrokeJoin.Bevel));
        var byCategory = new GlobeStyleByCategoryNode().Update("kind", new[] { "a" }, style: basis);
        var byValue = new GlobeStyleByValueNode().Update("v", 0, 1, basis, basis);
        foreach (var s in new[] { byCategory, byValue }.Cast<GlobeVectorStyle>())
        {
            Assert.Equal(new[] { 3f, 1f }, s.LineDash);
            Assert.Equal(SKStrokeCap.Square, s.LineCap);
            Assert.Equal(SKStrokeJoin.Bevel, s.LineJoin);
            var line = LineLayer(s, new[] { new FeatureLook(new Color4(1, 0, 0, 1), new Color4(0, 0, 0, 1), 2) });
            Assert.Equal(2, line.GetProperty("paint").GetProperty("line-dasharray").GetArrayLength());
            Assert.Equal("square", line.GetProperty("layout").GetProperty("line-cap").GetString());
            Assert.Equal("bevel", line.GetProperty("layout").GetProperty("line-join").GetString());
        }
    }

    // more than eight numbers is past the shader: the layer is left out and said (StyleUnsupportedException, lenient)
    [Fact]
    public void ADashOfMoreThanEightNumbersIsRefused()
    {
        var style = ((GlobeVectorStyle)GlobeStyleNodes.VectorStyle(lineDash: Enumerable.Repeat(1f, 10)));
        using var doc = JsonDocument.Parse(GeometryStyle.Json(new Geometry[] { Line }, style));
        var parsed = MapStyleDocument.Parse(doc.RootElement.Clone(), lenient: false);
        int line = Enumerable.Range(0, parsed.Layers.Count).First(i => parsed.Layers[i].Id == "line");
        var layer = GpuStyleLayer.Of(parsed, line)!;
        Assert.Throws<StyleUnsupportedException>(() => layer.Dashes(new StyleContext { Zoom = 14 }));
    }
}
