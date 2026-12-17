using System.Text;
using System.Text.Json;
using Stride.Core.Mathematics;

namespace VL.Globe.Tests.VectorTiles;

// The style editor's first step (2026-12-17): SetLayerVisible / Color / Width / Opacity change a MapLibre style's
// layers by id, applied where the style is loaded; what they cannot do comes back to their node.
public class StyleEditFacts
{
    static readonly byte[] Style = Encoding.UTF8.GetBytes("""
        {"version":8,"sources":{"t":{"type":"vector","tiles":["https://example.org/{z}/{x}/{y}.pbf"]}},
         "layers":[
           {"id":"water","type":"fill","source":"t","source-layer":"water","paint":{"fill-color":"#00f"}},
           {"id":"road_major","type":"line","source":"t","source-layer":"transportation"},
           {"id":"road_minor","type":"line","source":"t","source-layer":"transportation","paint":{"line-width":1}},
           {"id":"road_name","type":"symbol","source":"t","source-layer":"transportation_name"}]}
        """);

    static JsonElement Layer(byte[] style, string id)
        => JsonDocument.Parse(style).RootElement.GetProperty("layers").EnumerateArray().First(l => l.GetProperty("id").GetString() == id);

    [Fact]
    public void Visible_off_hides_the_layer_in_its_layout()
    {
        var edit = new StyleEdit("water", StyleEditKind.Visible, StyleEdits.Visibility(false));
        var styled = StyleEdits.Apply(Style, [edit]);
        Assert.Equal("none", Layer(styled, "water").GetProperty("layout").GetProperty("visibility").GetString());
        Assert.Equal("", edit.Problem);
    }

    [Fact]
    public void A_colour_goes_to_each_layer_types_own_property()
    {
        var styled = StyleEdits.Apply(Style, [new StyleEdit("*", StyleEditKind.Color, StyleEdits.Color(new Color4(1, 0, 0, 1)))]);
        Assert.Equal("rgba(255,0,0,1)", Layer(styled, "water").GetProperty("paint").GetProperty("fill-color").GetString());
        Assert.Equal("rgba(255,0,0,1)", Layer(styled, "road_major").GetProperty("paint").GetProperty("line-color").GetString());
        Assert.Equal("rgba(255,0,0,1)", Layer(styled, "road_name").GetProperty("paint").GetProperty("text-color").GetString());
    }

    [Fact]
    public void A_star_matches_every_id_that_starts_so_and_a_later_edit_wins()
    {
        var styled = StyleEdits.Apply(Style, [
            new StyleEdit("road_*", StyleEditKind.Width, StyleEdits.Number(4)),
            new StyleEdit("road_minor", StyleEditKind.Width, StyleEdits.Number(0.5f))]);
        Assert.Equal(4, Layer(styled, "road_major").GetProperty("paint").GetProperty("line-width").GetDouble());
        Assert.Equal(0.5, Layer(styled, "road_minor").GetProperty("paint").GetProperty("line-width").GetDouble());
        Assert.False(Layer(styled, "water").TryGetProperty("paint", out var p) && p.TryGetProperty("line-width", out _));
    }

    [Fact]
    public void What_an_edit_cannot_do_is_its_problem()
    {
        var missing = new StyleEdit("rail", StyleEditKind.Visible, StyleEdits.Visibility(false));
        var width = new StyleEdit("water", StyleEditKind.Width, StyleEdits.Number(3));
        var partly = new StyleEdit("road_*", StyleEditKind.Width, StyleEdits.Number(3));   // road_name is a symbol
        StyleEdits.Apply(Style, [missing, width, partly]);
        Assert.Equal("no layer 'rail' in the style", missing.Problem);
        Assert.Equal("no width on water (fill)", width.Problem);
        Assert.Equal("", partly.Problem);
    }

    [Fact]
    public void A_set_node_hands_out_the_same_style_until_something_changes()
    {
        var input = new MapLibreStyle("https://example.org/style.json");
        var node = new SetLayerColorNode();
        var a = node.Update(out var ok, out _, input, "water", new Color4(1, 0, 0, 1));
        Assert.Same(a, node.Update(out _, out _, input, "water", new Color4(1, 0, 0, 1)));
        Assert.True(ok);
        var b = node.Update(out _, out _, input, "water", new Color4(0, 1, 0, 1));
        Assert.NotSame(a, b);
        Assert.Equal(input.Source, b!.Source);
        Assert.Single(b.Edits);
        Assert.Empty(input.Edits);   // the input is never changed
        Assert.Same(input, node.Update(out _, out _, input, "", new Color4(0, 1, 0, 1)));   // no id: passed through
        Assert.Null(node.Update(out _, out _, null, "water", new Color4(0, 1, 0, 1)));
    }

    [Fact]
    public void Chained_set_nodes_keep_every_edit_in_order()
    {
        var input = new MapLibreStyle("https://example.org/style.json");
        var hidden = new SetLayerVisibleNode().Update(out _, out _, input, "water", false);
        var wide = new SetLayerWidthNode().Update(out _, out _, hidden, "road_*", 5);
        Assert.Equal([StyleEditKind.Visible, StyleEditKind.Width], wide!.Edits.Select(e => e.Kind));
    }

    [Fact]
    public async Task VectorTiles_loads_the_style_with_its_edits_and_the_set_node_shows_a_missing_layer()
    {
        var file = Path.Combine(Path.GetTempPath(), $"vlglobe-style-{Guid.NewGuid():N}.json");
        await File.WriteAllBytesAsync(file, Style);
        try
        {
            var setter = new SetLayerVisibleNode();
            var input = new MapLibreStyle(file);
            var style = setter.Update(out var before, out _, input, "rail", false);
            Assert.True(before);   // not known until the style is loaded
            var node = new GlobeVectorTilesNode();
            var layer = node.Update(out _, out _, out _, style: style, enabled: true);
            for (int i = 0; i < 200 && layer.Vector?.Document is null; i++) { await Task.Delay(20); node.Update(out _, out _, out _, style: style, enabled: true); }
            Assert.NotNull(layer.Vector?.Document);
            Assert.Same(style, setter.Update(out var ok, out var message, input, "rail", false));
            Assert.False(ok);
            Assert.Equal("no layer 'rail' in the style", message);
            node.Dispose();
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task The_default_style_can_be_changed_too()
    {
        var style = new SetLayerVisibleNode().Update(out _, out _, new MapLibreStyleDefaultNode().Update(), "water", false);
        using var node = new GlobeVectorTilesNode();
        // a template URL: the default style's sources replaced, so nothing is fetched to load it
        GlobeLayer Update() => node.Update(out _, out _, out _, url: "https://example.org/{z}/{x}/{y}.pbf", style: style, enabled: true);
        var layer = Update();
        for (int i = 0; i < 200 && layer.Vector?.Document is null; i++) { await Task.Delay(20); layer = Update(); }
        var water = layer.Vector!.Document!.Layers.First(l => l.Id == "water");
        Assert.Equal("none", water.Layout.GetProperty("visibility").GetString());
        Assert.Equal("", style!.Edits[0].Problem);
    }
}
