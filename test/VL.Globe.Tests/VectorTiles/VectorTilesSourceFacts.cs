using System.Text;
using System.Text.Json;

namespace VL.Globe.Tests.VectorTiles;

// VectorTiles as a source and an optional style (2026-12-17, docs/DESIGN-NODES-2.md): a user dropped VectorTiles
// with no style and saw one blue window. A bare source is now drawn in plain colours, every source layer, and a
// URL replaces a style's own vector source.
public class VectorTilesSourceFacts
{
    static string Tiles()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "VL.Globe.nuspec")))
            {
                var assets = Path.Combine(d.FullName, "test", "fixtures", "maplibre", "v6.19.0", "_assets", "tiles");
                Assert.True(Directory.Exists(assets), $"fetch the fixtures first: .\\tools\\Fetch-MapLibreFixtures.ps1 ({assets})");
                return assets;
            }
        throw new DirectoryNotFoundException("no VL.Globe.nuspec above the test assembly");
    }

    static MapStyleDocument Parse(byte[] style)
    {
        using var json = JsonDocument.Parse(style);
        var doc = MapStyleDocument.Parse(json.RootElement.Clone(), lenient: true);
        doc.Load = url => File.Exists(url) ? File.ReadAllBytes(url) : null;
        return doc;
    }

    [Fact]
    public void A_template_with_no_style_draws_the_fills_and_lines_of_every_source_layer()
    {
        var template = Path.Combine(Tiles(), "{z}-{x}-{y}.mvt");
        var doc = Parse(VectorTilesStyles.PlainStyle(template, VectorTilesStyles.Plain));
        var source = (VectorSource)doc.Sources["tiles"];
        Assert.Equal(VectorTilesStyles.TemplateMaxZoom, source.MaxZoom);
        var layers = Enumerable.Range(0, doc.Layers.Count).Select(i => GpuStyleLayer.Of(doc, i)).Where(l => l != null).Select(l => l!).ToList();
        var bucket = VectorBucketBuilder.Build(doc, source, layers, false, new TileKey(14, 8802, 5374), true, null, out _)!;
        var byLayer = bucket.Ranges.GroupBy(r => doc.Layers[r.Layer].Id).ToDictionary(g => g.Key, g => g.Count());
        // Berlin's tile holds water (polygons) and roads (lines): both drawn, though the style names neither
        Assert.True(byLayer.GetValueOrDefault("fill") >= 1, "no fills");
        Assert.True(byLayer.GetValueOrDefault("line") >= 2, "lines of one source layer only");
        Assert.Empty(doc.Skipped);
    }

    [Fact]
    public void A_url_is_a_template_or_a_tilejson()
    {
        Assert.Equal("https://example.org/{z}/{x}/{y}.pbf", (string?)VectorTilesStyles.Source("https://example.org/{z}/{x}/{y}.pbf")["tiles"]![0]);
        Assert.Equal(VectorTilesStyles.DefaultSource, (string?)VectorTilesStyles.Source(VectorTilesStyles.DefaultSource)["url"]);
    }

    [Fact]
    public void A_url_with_a_style_replaces_every_vector_source_and_keeps_the_rest()
    {
        var style = Encoding.UTF8.GetBytes("""
            {"version":8,"sources":{"openmaptiles":{"type":"vector","url":"https://tiles.example.org/planet"},
              "dem":{"type":"raster-dem","tiles":["https://dem/{z}/{x}/{y}.png"]}},
             "layers":[{"id":"water","type":"fill","source":"openmaptiles","source-layer":"water"}]}
            """);
        using var json = JsonDocument.Parse(VectorTilesStyles.ReplaceVectorSources(style, "https://mine.example.org/{z}/{x}/{y}.pbf"));
        var sources = json.RootElement.GetProperty("sources");
        Assert.Equal("https://mine.example.org/{z}/{x}/{y}.pbf", sources.GetProperty("openmaptiles").GetProperty("tiles")[0].GetString());
        Assert.False(sources.GetProperty("openmaptiles").TryGetProperty("url", out _));
        Assert.Equal("raster-dem", sources.GetProperty("dem").GetProperty("type").GetString());
        Assert.Equal("water", json.RootElement.GetProperty("layers")[0].GetProperty("source-layer").GetString());
    }

    // The default style (2026-12-17): Liberty, in the assembly, for a VectorTiles with neither Style nor Vector Style
    [Fact]
    public void The_default_style_is_in_the_assembly_and_reads_OpenMapTiles()
    {
        // its source is a TileJSON on the net; the tests read the fixture tiles instead
        var doc = Parse(VectorTilesStyles.ReplaceVectorSources(VectorTilesStyles.DefaultStyle(), Path.Combine(Tiles(), "{z}-{x}-{y}.mvt")));
        Assert.True(doc.Layers.Count > 50, $"{doc.Layers.Count} layers; skipped: {string.Join(" | ", doc.Skipped.Take(8))}");
        Assert.IsType<VectorSource>(doc.Sources["openmaptiles"]);
        var read = doc.Layers.Select(l => l.SourceLayer).OfType<string>().ToHashSet();
        Assert.Contains("transportation", read);
        Assert.Contains("water", read);
    }

    static bool OtherSchemaAfterBerlin(byte[] style)
    {
        var doc = Parse(VectorTilesStyles.ReplaceVectorSources(style, Path.Combine(Tiles(), "{z}-{x}-{y}.mvt")));
        Assert.False(VectorTilesStyles.OtherSchema(doc, out _));   // no tile yet: nothing to tell
        var complete = true;
        Assert.NotNull(doc.Tile(doc.Sources.Values.OfType<VectorSource>().First(), new TileKey(14, 8802, 5374), ref complete));
        return VectorTilesStyles.OtherSchema(doc, out _);
    }

    [Fact]
    public void Tiles_with_none_of_the_styles_layers_are_another_schema()
    {
        // MapLibre's fixture tiles are Mapbox Streets v6: "water", "road", "landuse" ... - Liberty shares "water"
        Assert.False(OtherSchemaAfterBerlin(VectorTilesStyles.DefaultStyle()));
        var onlyOpenMapTiles = Encoding.UTF8.GetBytes("""
            {"version":8,"sources":{"openmaptiles":{"type":"vector","url":"https://tiles.example.org/planet"}},
             "layers":[{"id":"roads","type":"line","source":"openmaptiles","source-layer":"transportation"}]}
            """);
        Assert.True(OtherSchemaAfterBerlin(onlyOpenMapTiles));
    }
}
