using VL.Globe.Engine.Gpu;
using VL.Globe.Tests.MapLibre;

namespace VL.Globe.Tests.Nodes;

// The Hillshade layer (docs/DESIGN-HILLSHADE.md): its shape, MapLibre's defaults, what it says and when.
public class HillshadeFacts
{
    [Fact]
    public void Its_pins_are_in_vvvvs_order_with_the_layer_switches_last()
    {
        var pins = typeof(HillshadeNode).GetMethod("Update")!.GetParameters().Select(p => p.Name!).ToArray();
        Assert.Equal(new[] { "success", "errorMessage", "terrain", "intensity", "direction", "method", "blendMode", "slot", "altitude", "anchor",
            "shadowColor", "highlightColor", "accentColor", "opacity", "name", "enabled" }, pins);
    }

    [Fact]
    public void Dropped_in_bare_it_is_on_and_paints_with_MapLibres_defaults()
    {
        var layer = new HillshadeNode().Update(out _, out _, GlobeTerrain.Mapterhorn());
        Assert.True(layer.Enabled);
        var p = layer.Hillshade!;
        // maplibre-style-spec layers#hillshade: exaggeration 0.5, direction 335, altitude 45, anchor viewport, standard
        Assert.Equal(0.5f, p.Exaggeration);
        Assert.Equal(335f, p.Direction, 3);
        Assert.Equal(45f, p.Altitude, 3);
        Assert.True(p.AnchorViewport);
        Assert.Equal(HillshadeMethod.Standard, p.Method);
        var d = p.Draw();
        Assert.Equal(new global::Stride.Core.Mathematics.Vector4(0, 0, 0, 1), d.Shadow);
        Assert.Equal(new global::Stride.Core.Mathematics.Vector4(1, 1, 1, 1), d.Highlight);
        // not MapLibre's (it paints over, Normal): the maintainer's choice, 2026-12-19 (DESIGN-HILLSHADE section 9)
        Assert.Equal(GlobeBlendMode.Multiply2x, p.Blend);
        Assert.Equal(GlobeBlendMode.Multiply2x, d.Blend);
    }

    // saved patches store the mode's name: Normal and Multiply keep theirs (Multiply now only darkens)
    [Fact]
    public void Its_blend_modes_are_Skias_names_and_Multiply2x()
        => Assert.Equal(new[] { "Normal", "Multiply", "Multiply2x", "Screen", "Darken", "Lighten" }, Enum.GetNames<GlobeBlendMode>());

    [Fact]
    public void Without_a_terrain_it_says_so_and_switched_off_it_says_nothing()
    {
        var node = new HillshadeNode();
        node.Update(out bool success, out string error);
        Assert.False(success);
        Assert.Equal("no Terrain connected", error);
        node.Update(out success, out error, enabled: false);
        Assert.True(success);
        Assert.Equal("", error);
        node.Update(out success, out error, GlobeTerrain.Mapterhorn());
        Assert.True(success);
        Assert.Equal("", error);
    }

    [Fact]
    public void It_shades_only_while_its_terrain_is_switched_on_and_credits_it_then()
    {
        var terrain = GlobeTerrain.Mapterhorn();
        var node = new HillshadeNode();
        var layer = node.Update(out _, out _, terrain);
        Assert.False(layer.IsShading);
        Assert.False(layer.HasContent);
        Assert.Equal("", GlobeNode.AttributionOf(layer));
        terrain.Enabled = true;
        layer = node.Update(out _, out _, terrain);
        Assert.True(layer.IsShading);
        Assert.Equal(GlobeTerrain.MapterhornAttribution, GlobeNode.AttributionOf(layer));
    }

    [Fact]
    public void On_the_globes_own_terrain_the_credit_appears_once()
    {
        var terrain = GlobeTerrain.Mapterhorn();
        terrain.Enabled = true;
        var shade = new HillshadeNode().Update(out _, out _, terrain);
        var group = new GlobeLayer { Children = new[] { new GlobeLayer { Attribution = "© OpenStreetMap contributors" }, shade } };
        Assert.Equal("© OpenStreetMap contributors | © Mapterhorn", GlobeNode.AttributionOf(group, terrain));
    }

    [Theory]
    [InlineData("fill", "landuse", false)]
    [InlineData("fill", "water", false)]
    [InlineData("line", "waterway", false)]
    [InlineData("line", "park", false)]
    [InlineData("background", null, false)]
    [InlineData("line", "transportation", true)]
    [InlineData("fill", "building", true)]
    [InlineData("fill-extrusion", "building", true)]
    [InlineData("symbol", "place", true)]
    [InlineData("line", "streets", true)]
    [InlineData("line", "road", true)]
    [InlineData("line", "roads", true)]
    public void Under_Roads_go_before_the_first_road_building_or_label(string type, string? sourceLayer, bool before)
    {
        var none = System.Text.Json.JsonDocument.Parse("{}").RootElement;
        var layer = new VL.Globe.Engine.Styling.MapStyleDocument.Layer("x", type, "s", sourceLayer, null, none, none, 0, 24);
        Assert.Equal(before, VL.Globe.Engine.Gpu.GpuVectorTiles.IsRoadBuildingOrLabel(layer));
    }

    [Fact]
    public void The_Middle_slot_goes_into_the_nearest_vector_style_under_it_and_Top_stays_where_it_stands()
    {
        var terrain = GlobeTerrain.Mapterhorn();
        terrain.Enabled = true;
        using var styleA = new VL.Globe.Engine.VectorTiles.VectorTileService("a");
        using var styleB = new VL.Globe.Engine.VectorTiles.VectorTileService("b");
        var a = new GlobeLayer { Vector = styleA };
        var b = new GlobeLayer { Vector = styleB };
        var middle = new HillshadeNode().Update(out _, out _, terrain, slot: LayerSlot.Middle);
        var top = new HillshadeNode().Update(out _, out _, terrain);
        var layers = GlobeNode.GpuLayersOf(new[] { a, b, middle, top });
        Assert.Equal(3, layers.Count);
        Assert.Null(layers[0].Middle);
        Assert.Same(styleB, layers[1].Vector);
        Assert.Same(middle.Hillshade, Assert.Single(layers[1].Middle!).Hillshade);
        Assert.Same(top.Hillshade, layers[2].Hillshade);
        // nothing under it to go into: drawn where it stands
        var alone = GlobeNode.GpuLayersOf(new[] { middle });
        Assert.Same(middle.Hillshade, Assert.Single(alone).Hillshade);
    }

    [Fact]
    public void Nothing_changed_hands_out_the_same_layer_and_paint()
    {
        var node = new HillshadeNode();
        var terrain = GlobeTerrain.Mapterhorn();
        var a = node.Update(out _, out _, terrain);
        var paint = a.Hillshade;
        var b = node.Update(out _, out _, terrain);
        Assert.Same(a, b);
        Assert.Same(paint, b.Hillshade);
        var c = node.Update(out _, out _, terrain, intensity: 0.3f);
        Assert.NotSame(paint, c.Hillshade);
    }

    [Fact]
    public void Two_sources_tiles_of_one_key_get_two_slices_of_the_DEM_atlas()
    {
        // terrain's DEM and a hillshade's own may hold the same tile; keyed by the key alone they took one slice
        var key = new TileKey(10, 530, 360);
        var flat = new float[256 * 256];
        var high = Enumerable.Repeat(1000f, 256 * 256).ToArray();
        var a = new DemPyramid().Add(key, flat, 256).Single(t => t.Key == key);
        var b = new DemPyramid().Add(key, high, 256).Single(t => t.Key == key);
        GpuFixtureRenderer.Locked(() =>
        {
            using var atlas = new DemAtlas(GpuFixtureRenderer.Device);
            int sa = atlas.SlotOf(a, 1), sb = atlas.SlotOf(b, 1);
            Assert.NotEqual(sa, sb);
            Assert.Equal(sa, atlas.SlotOf(a, 2));
            return 0;
        });
    }
}
