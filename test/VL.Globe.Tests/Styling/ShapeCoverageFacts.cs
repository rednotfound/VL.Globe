using System.Text.Json;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Stride.Core.Mathematics;

namespace VL.Globe.Tests.Styling;

// The foundation of docs/DESIGN-DATAVIZ.md (rounds 2 and 3, 2026-12-23): every NetTopologySuite geometry kind a family
// package hands out is drawn by Geometry/FeatureLayer; what cannot be drawn is said (SRID, invalid, past 85 degrees);
// longitudes past +-180 are wrapped into the world, and a polygon's outline is not stroked along the cut.
public class ShapeCoverageFacts
{
    static readonly WKTReader Wkt = new();
    static readonly GlobeVectorStyle Style = new(new Color4(1, 0, 0, 0.3f), new Color4(1, 0, 0, 1), 3);
    // the z10 tile with Tokyo in it
    static readonly TileKey Tokyo = new(10, 909, 403);

    static VectorBucket? Build(IReadOnlyList<Geometry> geometries, TileKey key)
    {
        using var parsed = JsonDocument.Parse(GeometryStyle.Json(geometries, Style));
        var doc = MapStyleDocument.Parse(parsed.RootElement.Clone(), lenient: false);
        var source = doc.Sources.First().Value;
        var layers = Enumerable.Range(0, doc.Layers.Count).Select(i => GpuStyleLayer.Of(doc, i)).Where(l => l != null).Select(l => l!).ToList();
        var bucket = VectorBucketBuilder.Build(doc, source, layers, false, key, true, null, out bool complete);
        Assert.True(complete);
        return bucket;
    }

    [Theory]
    [InlineData("POINT (139.76 35.68)", false, false, true)]
    [InlineData("MULTIPOINT ((139.76 35.68), (139.77 35.69))", false, false, true)]
    [InlineData("LINESTRING (139.74 35.68, 139.78 35.685)", false, true, false)]
    [InlineData("LINEARRING (139.74 35.66, 139.78 35.66, 139.78 35.70, 139.74 35.66)", false, true, false)]
    [InlineData("MULTILINESTRING ((139.74 35.68, 139.78 35.685), (139.74 35.70, 139.78 35.71))", false, true, false)]
    [InlineData("POLYGON ((139.70 35.60, 139.80 35.60, 139.80 35.70, 139.70 35.70, 139.70 35.60), (139.73 35.63, 139.77 35.63, 139.77 35.67, 139.73 35.67, 139.73 35.63))", true, true, false)]
    [InlineData("MULTIPOLYGON (((139.70 35.60, 139.72 35.60, 139.72 35.62, 139.70 35.60)), ((139.75 35.65, 139.77 35.65, 139.77 35.67, 139.75 35.65)))", true, true, false)]
    [InlineData("GEOMETRYCOLLECTION (POINT (139.76 35.68), GEOMETRYCOLLECTION (LINESTRING (139.74 35.68, 139.78 35.685), POLYGON ((139.70 35.60, 139.72 35.60, 139.72 35.62, 139.70 35.60))))", true, true, true)]
    [InlineData("POLYGON Z ((139.70 35.60 10, 139.80 35.60 20, 139.80 35.70 30, 139.70 35.60 10))", true, true, false)]
    public void EveryGeometryKindIsDrawn(string wkt, bool fill, bool line, bool circle)
    {
        var bucket = Build(new[] { Wkt.Read(wkt) }, Tokyo);
        Assert.NotNull(bucket);
        Assert.Equal(fill, bucket!.Ranges.Any(r => r.Kind == RangeKind.Fill));
        Assert.Equal(line, bucket.Ranges.Any(r => r.Kind == RangeKind.Line));
        Assert.Equal(circle, bucket.CircleIndices.Length > 0);
        bucket.Release();
    }

    // an empty Point has no Coordinate: inside a collection it threw while the GeoJSON was written
    [Fact]
    public void EmptyPartsInsideACollectionAreLeftOut()
    {
        var g = Wkt.Read("GEOMETRYCOLLECTION (POINT EMPTY, POINT (139.76 35.68), POLYGON EMPTY, LINESTRING EMPTY)");
        var bucket = Build(new[] { g }, Tokyo);
        Assert.NotNull(bucket);
        Assert.True(bucket!.CircleIndices.Length > 0);
        bucket.Release();
        var multi = Wkt.Read("MULTIPOLYGON (EMPTY, ((139.70 35.60, 139.72 35.60, 139.72 35.62, 139.70 35.60)))");
        Assert.NotNull(Build(new[] { multi }, Tokyo));
    }

    static (bool Success, string Message, GlobeLayer Layer) Draw(params Geometry[] geometries)
    {
        var node = new GlobeGeometryLayerNode();
        var layer = node.Update(out bool success, out string message, geometries);
        return (success, message, layer);
    }

    [Fact]
    public void WebMercatorMetresAreDrawnWhereTheirLongitudeAndLatitudeAre()
    {
        // Tokyo Station in EPSG:3857
        var p = new GeometryFactory(new PrecisionModel(), 3857).CreatePoint(new Coordinate(15557300.0, 4257000.0));
        var (success, message, layer) = Draw(p);
        Assert.True(success, message);
        var drawn = Assert.Single(layer.Geometries);
        Assert.Equal(4326, drawn.SRID);
        Assert.Equal(139.75, drawn.Coordinate.X, 2);
        Assert.Equal(35.69, drawn.Coordinate.Y, 1);
        Assert.Equal(3857, p.SRID);   // the user's geometry is not changed
    }

    [Fact]
    public void AnotherSridIsRefusedAndSaid()
    {
        var rd = new GeometryFactory(new PrecisionModel(), 28992).CreatePoint(new Coordinate(155000, 463000));
        var ok = new GeometryFactory(new PrecisionModel(), 4326).CreatePoint(new Coordinate(139.76, 35.68));
        var (success, message, layer) = Draw(rd, ok);
        Assert.False(success);
        Assert.Equal("1 of 2 not drawn: EPSG:28992 not supported", message);
        Assert.Single(layer.Geometries);
    }

    // the user, 2026-12-23: Natural Earth's own USA and Sudan are invalid - drawn as they are, and said; since 2026-12-25
    // in the log, not as the node's warning (drawn is not a failure)
    [Fact]
    public void AnInvalidPolygonIsDrawnAndSaid()
    {
        // two lobes of different size crossing at (139.75, 35.65); a perfectly even bowtie has a net area of 0 and the
        // fill's quick path takes it for nothing to fill - real borders are never that even
        var crossed = Wkt.Read("POLYGON ((139.70 35.60, 139.80 35.70, 139.80 35.60, 139.72 35.68, 139.70 35.60))");
        Assert.False(crossed.IsValid);
        var (success, message, layer) = Draw(crossed);
        Assert.True(success, message);
        Assert.Equal("", message);
        Assert.Equal("invalid: drawn as they are, may look wrong", GlobeLayer.Prepare(new[] { crossed }).Note);
        Assert.Single(layer.Geometries);
        var bucket = Build(layer.Geometries, Tokyo);
        Assert.Contains(bucket!.Ranges, r => r.Kind == RangeKind.Fill);
        bucket.Release();
    }

    // a ring with a hole goes past the quick path to NTS, whose triangulator refuses a crossed shell: the fill comes from
    // GeometryFixer's version of it (the triangles only)
    [Fact]
    public void ACrossedPolygonWithAHoleIsStillFilled()
    {
        var crossed = Wkt.Read("POLYGON ((139.60 35.50, 139.90 35.80, 139.90 35.50, 139.62 35.78, 139.60 35.50), (139.84 35.56, 139.87 35.56, 139.87 35.59, 139.84 35.56))");
        Assert.False(crossed.IsValid);
        var bucket = Build(new[] { crossed }, Tokyo);
        Assert.Contains(bucket!.Ranges, r => r.Kind == RangeKind.Fill);
        bucket.Release();
    }

    [Fact]
    public void ANaNCoordinateIsNotDrawnAndSaid()
    {
        var p = new GeometryFactory().CreatePoint(new Coordinate(double.NaN, 35.68));
        var (success, message, layer) = Draw(p);
        Assert.False(success);
        Assert.Equal("not drawn: coordinates not numbers", message);
        Assert.Empty(layer.Geometries);
    }

    [Fact]
    public void AShapePastTheMercatorLimitIsDrawnAndSaid()
    {
        var arctic = Wkt.Read("POLYGON ((0 80, 10 80, 10 89, 0 89, 0 80))");
        var (success, message, layer) = Draw(arctic);
        Assert.True(success, message);
        Assert.Equal("", message);
        Assert.Equal("beyond 85.05 degrees latitude: drawn up to it", GlobeLayer.Prepare(new[] { arctic }).Note);
        Assert.Single(layer.Geometries);
    }

    [Fact]
    public void FeatureLayerSaysTheSameAndKeepsTheUsersFeatures()
    {
        var rd = new NetTopologySuite.Features.Feature(new GeometryFactory(new PrecisionModel(), 28992).CreatePoint(new Coordinate(155000, 463000)), new NetTopologySuite.Features.AttributesTable());
        var ok = new NetTopologySuite.Features.Feature(new GeometryFactory(new PrecisionModel(), 3857).CreatePoint(new Coordinate(15557300.0, 4257000.0)), new NetTopologySuite.Features.AttributesTable());
        var node = new GlobeFeatureLayerNode();
        var layer = node.Update(out bool success, out string message, new[] { rd, ok });
        Assert.False(success);
        Assert.Equal("1 of 2 not drawn: EPSG:28992 not supported", message);
        Assert.Same(ok, Assert.Single(layer.Features!));
        Assert.Equal(4326, Assert.Single(layer.Geometries).SRID);
    }

    // FromWKT hands new equal objects every frame: the check (IsValid, n log n) runs once per content, not per frame
    [Fact]
    public void TheCheckRunsOncePerContent()
    {
        var layer = new GlobeLayer();
        List<Geometry?> Fresh(double x) => new() { Wkt.Read($"POLYGON (({x} 35.6, 139.8 35.6, 139.8 35.7, {x} 35.6))") };
        var first = layer.PrepareOnce(Fresh(139.7));
        Assert.Same(first.Drawn, layer.PrepareOnce(Fresh(139.7)).Drawn);
        Assert.NotSame(first.Drawn, layer.PrepareOnce(Fresh(139.71)).Drawn);
        var big = new GeometryFactory(new PrecisionModel(), 4326);
        var ring = Enumerable.Range(0, 100_000).Select(i => new Coordinate(139 + Math.Cos(i * 2 * Math.PI / 100_000), 35 + Math.Sin(i * 2 * Math.PI / 100_000))).ToList();
        ring.Add(ring[0]);
        List<Geometry?> Big() => new() { big.CreatePolygon(ring.ToArray()) };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        layer.PrepareOnce(Big());
        double once = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        layer.PrepareOnce(Big());
        double again = sw.Elapsed.TotalMilliseconds;
        Assert.True(again < once, $"100,000 vertices: checked in {once:0.0} ms, the same content again in {again:0.0} ms");
    }

    // A line written across the antimeridian as MapLibre's example writes it (lng + 360): both sides drawn, inside the world
    [Fact]
    public void LongitudesPast180AreWrappedIntoTheWorld()
    {
        var line = Wkt.Read("LINESTRING (170 0, 190 0)");
        using var parsed = JsonDocument.Parse(GeometryStyle.Json(new[] { line }, Style));
        var doc = MapStyleDocument.Parse(parsed.RootElement.Clone(), lenient: false);
        var table = ((GeoJsonSource)doc.Sources.First().Value).Features!;
        var xs = new List<double>();
        foreach (var f in table) foreach (var part in f.Parts) foreach (var ring in part) foreach (var p in ring.Span) xs.Add(p.X);
        Assert.Equal(2, table.Count);
        Assert.All(xs, x => Assert.InRange(x, 0, 1));
        Assert.Contains(xs, x => x > 0.97);    // 170 .. 180
        Assert.Contains(xs, x => x < 0.03);    // -180 .. -170
    }

    // An RFC 7946 cut part ends on +-180: its outline is not stroked along the cut
    [Fact]
    public void APolygonsOutlineIsNotDrawnAlongTheAntimeridian()
    {
        int LineIndices(string wkt)
        {
            var bucket = Build(new[] { Wkt.Read(wkt) }, new TileKey(2, 3, 1));
            Assert.NotNull(bucket);
            int n = bucket!.Ranges.Where(r => r.Kind == RangeKind.Line).Sum(r => r.Count);
            bucket.Release();
            return n;
        }
        int touching = LineIndices("POLYGON ((170 10, 180 10, 180 20, 170 20, 170 10))");
        int inside = LineIndices("POLYGON ((169 10, 179 10, 179 20, 169 20, 169 10))");
        Assert.True(touching < inside * 0.9, $"{touching} line indices touching 180, {inside} one degree inside");
    }
}
