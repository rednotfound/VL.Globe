using System.Text.Json;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;

namespace VL.Globe.Tests.Styling;

// Style by value (docs/DESIGN-GIS-1.md section 5): StyleByValue, StyleByCategory and Extrusion give each feature of a
// FeatureLayer its own look; FeatureLayer writes the looks into the features' GeoJSON properties and the GPU's style
// reads them back. Here the looks; GpuStyleByValueFacts draws them.
public class StyleByValueFacts
{
    static readonly GeometryFactory F = new();

    static Geometry Box(double w, double s, double size = 0.01) =>
        F.CreatePolygon(new[] { new Coordinate(w, s), new Coordinate(w + size, s), new Coordinate(w + size, s + size), new Coordinate(w, s + size), new Coordinate(w, s) });

    static IFeature With(string name, object? value, double w = 139.7) =>
        new Feature(Box(w, 35.6), value is null ? new AttributesTable() : new AttributesTable { { name, value } });

    static readonly Color4 Black = new(0, 0, 0, 1), White = new(1, 1, 1, 1);

    static GlobeLayer Layer(GlobeVectorStyle style, out bool success, out string error, params IFeature[] features)
        => new GlobeFeatureLayerNode().Update(out success, out error, features, style);

    [Fact]
    public void AValueBetweenMinAndMaxGetsTheColourAsFarAlongTheRamp()
    {
        var style = new GlobeStyleByValueNode().Update("pop", 0, 10, colors: new[] { Black, White });
        var layer = Layer(style, out bool ok, out _, With("pop", 0), With("pop", 5), With("pop", 10), With("pop", 20), With("pop", -3));
        Assert.True(ok);
        Assert.Equal(new[] { 0f, 0.5f, 1f, 1f, 0f }, layer.Looks!.Select(l => l.Fill.R));
    }

    [Fact]
    public void ThreeColoursAreEvenlySpacedFromMinToMax()
    {
        var red = new Color4(1, 0, 0, 1);
        var style = new GlobeStyleByValueNode().Update("v", 0, 1, colors: new[] { Black, red, White });
        var looks = Layer(style, out _, out _, With("v", 0.25), With("v", 0.5), With("v", 0.75)).Looks!;
        Assert.Equal(new Color4(0.5f, 0, 0, 1), looks[0].Fill);
        Assert.Equal(red, looks[1].Fill);
        Assert.Equal(new Color4(1, 0.5f, 0.5f, 1), looks[2].Fill);
    }

    [Fact]
    public void WithoutColoursTheFillLineAndWidthBlendBetweenTheTwoStyles()
    {
        var thin = new GlobeVectorStyle(Black, Black, 1);
        var thick = new GlobeVectorStyle(White, White, 5);
        var look = Layer(new GlobeStyleByValueNode().Update("v", 0, 4, thin, thick), out _, out _, With("v", 1)).Looks![0];
        Assert.Equal(0.25f, look.Fill.R);
        Assert.Equal(0.25f, look.Line.R);
        Assert.Equal(2f, look.Width);
    }

    [Fact]
    public void ANodeDroppedInWithOnlyAnAttributeDrawsARamp()
    {
        var looks = Layer(new GlobeStyleByValueNode().Update("v", 0, 1), out _, out _, With("v", 0), With("v", 1)).Looks!;
        Assert.NotEqual(looks[0].Fill, looks[1].Fill);
    }

    [Fact]
    public void AFeatureWithoutANumberIsNotDrawnAndCounted()
    {
        var style = new GlobeStyleByValueNode().Update("pop", 0, 10, colors: new[] { Black, White });
        var layer = Layer(style, out bool ok, out string error,
            With("pop", 1), With("pop", null), With("pop", "lots"), With("pop", true), With("pop", "7.5"), With("pop", double.NaN));
        Assert.False(ok);
        Assert.Equal("4 of 6 not drawn: no number in 'pop'", error);
        // the drawn ones, in order, with their features, so Pick hands back the right one
        Assert.Equal(2, layer.Geometries.Count);
        Assert.Equal(new object[] { 1, "7.5" }, layer.Features!.Select(f => f.Attributes["pop"]));
        Assert.Equal(0.75f, layer.Looks![1].Fill.R);
    }

    [Fact]
    public void TheLayersOpacityFadesEveryLook()
    {
        var style = new GlobeStyleByValueNode().Update("v", 0, 1, colors: new[] { Black, White });
        var layer = new GlobeFeatureLayerNode().Update(out _, out _, new[] { With("v", 1) }, style, opacity: 0.5f);
        Assert.Equal(0.5f, layer.Looks![0].Fill.A);
        Assert.Equal(0.5f, layer.Looks![0].Line.A);
    }

    [Fact]
    public void TheStyleStaysTheSameObjectWhileItsInputsHoldTheSameValues()
    {
        var node = new GlobeStyleByValueNode();
        var first = node.Update("v", 0, 1, new GlobeVectorStyle(Black, Black, 1), null, new[] { Black, White });
        // as vvvv feeds it: a static VectorStyle and a Spread rebuilt every frame, equal
        var again = node.Update("v", 0, 1, new GlobeVectorStyle(Black, Black, 1), null, new List<Color4> { Black, White });
        Assert.Same(first, again);
        Assert.Equal(1, node.StylesBuilt);
        Assert.NotSame(first, node.Update("v", 0, 2, new GlobeVectorStyle(Black, Black, 1), null, new[] { Black, White }));
    }

    [Fact]
    public void ACategoryGetsItsColourAndEveryOtherFeatureTheStylesFill()
    {
        var red = new Color4(1, 0, 0, 1);
        var basis = new GlobeVectorStyle(White, Black, 3);
        var style = new GlobeStyleByCategoryNode().Update("kind", new[] { "park", "3" }, new[] { red, Black }, basis);
        var layer = Layer(style, out bool ok, out _, With("kind", "park"), With("kind", 3), With("kind", "lake"), With("kind", null));
        Assert.True(ok);   // a feature outside the categories is drawn, in the fallback (MapLibre's match)
        Assert.Equal(new[] { red, Black, White, White }, layer.Looks!.Select(l => l.Fill));
        Assert.All(layer.Looks!, l => Assert.Equal(3f, l.Width));
    }

    [Fact]
    public void CategoriesPairWithColoursAsForEachDoesTheShorterDecides()
    {
        var red = new Color4(1, 0, 0, 1);
        var style = new GlobeStyleByCategoryNode().Update("k", new[] { "a", "b" }, new[] { red }, new GlobeVectorStyle(White, White, 1));
        var looks = Layer(style, out _, out _, With("k", "a"), With("k", "b")).Looks!;
        Assert.Equal(red, looks[0].Fill);
        Assert.Equal(White, looks[1].Fill);
    }

    [Fact]
    public void CategoriesWithoutColoursGetDistinctOnes()
    {
        var looks = Layer(new GlobeStyleByCategoryNode().Update("k", new[] { "a", "b", "c" }), out _, out _, With("k", "a"), With("k", "b"), With("k", "c")).Looks!;
        Assert.Equal(3, looks.Select(l => l.Fill).Distinct().Count());
    }

    [Fact]
    public void ExtrusionRaisesEachPolygonByItsValueTimesScale()
    {
        var style = new GlobeExtrusionNode().Update(new GlobeStyleByValueNode().Update("pop", 0, 10), "floors", 3);
        var layer = Layer(style, out bool ok, out string error,
            new Feature(Box(139.7, 35.6), new AttributesTable { { "pop", 5 }, { "floors", 10 } }),
            new Feature(Box(139.8, 35.6), new AttributesTable { { "pop", 5 } }));
        Assert.False(ok);
        Assert.Equal("1 of 2 not drawn: no number in 'pop' or no number in 'floors'", error);
        Assert.Equal(30, layer.Looks!.Single().Height);
    }

    [Fact]
    public void ExtrusionOfAPlainStyleKeepsItsColours()
    {
        var plain = new GlobeVectorStyle(new Color4(0, 1, 0, 1), Black, 2);
        var look = Layer(new GlobeExtrusionNode().Update(plain, "h"), out _, out _, With("h", 12)).Looks!.Single();
        Assert.Equal(new FeatureLook(new Color4(0, 1, 0, 1), Black, 2, 12), look);
    }

    [Fact]
    public void AGeometryLayerWithAStyleThatReadsAttributesSaysSo()
    {
        var style = new GlobeStyleByValueNode().Update("v", 0, 1);
        new GlobeGeometryLayerNode().Update(out bool ok, out string error, new[] { Box(139.7, 35.6) }, style);
        Assert.False(ok);
        Assert.Contains("FeatureLayer", error);
    }

    [Fact]
    public void TheLooksGoIntoTheFeaturesPropertiesAndTheStyleReadsThemBack()
    {
        var style = new GlobeStyleByValueNode().Update("v", 0, 1, colors: new[] { Black, White });
        var layer = Layer(style, out _, out _, With("v", 0), With("v", 1));
        var json = GeometryStyle.Json(layer.Geometries, layer.Style, layer.Looks);
        using var parsed = JsonDocument.Parse(json);
        var features = parsed.RootElement.GetProperty("sources").GetProperty("shapes").GetProperty("data").GetProperty("features");
        Assert.Equal("rgba(0,0,0,1)", features[0].GetProperty("properties").GetProperty("f").GetString());
        Assert.Equal("rgba(255,255,255,1)", features[1].GetProperty("properties").GetProperty("f").GetString());

        var doc = MapStyleDocument.Parse(parsed.RootElement.Clone(), lenient: false);
        Assert.Empty(doc.Skipped);
        var layers = Enumerable.Range(0, doc.Layers.Count).Select(i => GpuStyleLayer.Of(doc, i)).Where(l => l != null).Select(l => l!).ToList();
        var bucket = VectorBucketBuilder.Build(doc, doc.Sources.First().Value, layers, false, new TileKey(10, 909, 403), true, null, out bool complete);
        Assert.True(complete);
        Assert.Contains(bucket!.Ranges, r => r.Kind == RangeKind.Fill);
        bucket.Release();
    }

    [Fact]
    public void WithHeightsPolygonsBecomeAnExtrusion()
    {
        var style = new GlobeExtrusionNode().Update(null, "h");
        var layer = Layer(style, out _, out _, With("h", 40));
        var json = GeometryStyle.Json(layer.Geometries, layer.Style, layer.Looks);
        using var parsed = JsonDocument.Parse(json);
        var doc = MapStyleDocument.Parse(parsed.RootElement.Clone(), lenient: true);   // as VectorTileService reads every style: a strict parse refuses fill-extrusion
        Assert.Empty(doc.Skipped);
        var layers = Enumerable.Range(0, doc.Layers.Count).Select(i => GpuStyleLayer.Of(doc, i)).Where(l => l != null).Select(l => l!).ToList();
        var bucket = VectorBucketBuilder.Build(doc, doc.Sources.First().Value, layers, false, new TileKey(10, 909, 403), true, null, out _);
        Assert.Contains(bucket!.Ranges, r => r.Kind == RangeKind.Extrusion);
        Assert.DoesNotContain(bucket.Ranges, r => r.Kind == RangeKind.Fill);
        bucket.Release();
    }
}
