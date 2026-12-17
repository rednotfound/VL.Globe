using System.Text;
using System.Text.Json;
using SkiaSharp;
using VL.Skia;

namespace VL.Globe.Tests.VectorTiles;

// The Style Editor window (2026-12-17, docs/DESIGN-STYLE-EDITOR.md step 2): its model writes the style file
// with the Set... nodes' edits, keeps undo, takes a change made on disk elsewhere; the node reads it again.
public sealed class StyleEditorFacts : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"vlglobe-editor-{Guid.NewGuid():N}");
    string File1 => Path.Combine(_dir, "style.json");

    public StyleEditorFacts() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    const string Style = """
        {"version":8,"name":"Test — 测试","sources":{"t":{"type":"vector","tiles":["https://example.org/{z}/{x}/{y}.pbf"]}},
         "layers":[
           {"id":"background","type":"background","paint":{"background-color":"#f8f4f0"}},
           {"id":"water","type":"fill","source":"t","source-layer":"water","paint":{"fill-color":"#aad3df"}},
           {"id":"road","type":"line","source":"t","source-layer":"transportation","paint":{"line-color":"#fff","line-width":{"stops":[[10,1],[16,6]]}}},
           {"id":"label","type":"symbol","source":"t","source-layer":"place","layout":{"visibility":"none"}}]}
        """;

    StyleFileSession Open()
    {
        File.WriteAllText(File1, Style);
        return new StyleFileSession(File1);
    }

    [Fact]
    public void It_lists_the_layers_with_what_the_window_shows()
    {
        var s = Open();
        Assert.Null(s.Problem);
        Assert.Equal(["background", "water", "road", "label"], s.Layers.Select(l => l.Id));
        var water = s.Layers[1];
        Assert.True(water.Visible);
        Assert.Equal(0xaa / 255.0, water.Color!.Value.R, 3);
        var road = s.Layers[2];
        Assert.True(road.WidthIsExpression);
        Assert.Null(road.Width);
        Assert.True(road.HasWidth);
        Assert.False(s.Layers[1].HasWidth);
        Assert.False(s.Layers[3].Visible);
    }

    [Fact]
    public void A_change_is_written_to_the_file_and_undone_there_too()
    {
        var s = Open();
        s.Apply(new StyleEdit("water", StyleEditKind.Color, StyleEdits.Color(new global::Stride.Core.Mathematics.Color4(1, 0, 0, 1))));
        var written = JsonDocument.Parse(File.ReadAllText(File1)).RootElement;
        Assert.Equal("rgba(255,0,0,1)", written.GetProperty("layers")[1].GetProperty("paint").GetProperty("fill-color").GetString());
        Assert.Equal("Test — 测试", written.GetProperty("name").GetString());
        Assert.Contains("测试", File.ReadAllText(File1));   // not escaped: readable, as Maputnik writes it
        Assert.Equal(1.0, s.Layers[1].Color!.Value.R, 3);
        Assert.True(s.CanUndo);

        s.Undo();
        Assert.Equal("#aad3df", JsonDocument.Parse(File.ReadAllText(File1)).RootElement.GetProperty("layers")[1].GetProperty("paint").GetProperty("fill-color").GetString());
        Assert.True(s.CanRedo);
        s.Redo();
        Assert.Equal(1.0, s.Layers[1].Color!.Value.R, 3);
        Assert.False(s.ChangedOnDisk());   // its own writes are not a change from elsewhere
    }

    [Fact]
    public void A_change_that_changes_nothing_is_not_an_undo_step()
    {
        var s = Open();
        s.Apply(new StyleEdit("water", StyleEditKind.Visible, StyleEdits.Visibility(true)));
        Assert.True(s.CanUndo);   // the layout and its visibility were added
        s.Apply(new StyleEdit("water", StyleEditKind.Visible, StyleEdits.Visibility(true)));
        s.Undo();
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void A_file_saved_elsewhere_is_seen_and_read_again()
    {
        var s = Open();
        s.Apply(new StyleEdit("water", StyleEditKind.Visible, StyleEdits.Visibility(false)));
        File.WriteAllText(File1, Style.Replace("#aad3df", "#000000"));
        File.SetLastWriteTimeUtc(File1, DateTime.UtcNow.AddSeconds(5));
        Assert.True(s.ChangedOnDisk());
        s.Reload();
        Assert.Equal(0, s.Layers[1].Color!.Value.R);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void A_missing_file_is_made_from_the_default_style()
    {
        var path = Path.Combine(_dir, "new", "mine.json");
        var s = new StyleFileSession(path);
        Assert.False(s.Exists);
        Assert.NotNull(s.Problem);
        StyleFileSession.CreateFromDefault(path);
        s.Reload();
        Assert.Null(s.Problem);
        Assert.Contains(s.Layers, l => l.Id == "water");
        Assert.True(s.Layers.Count > 50);
    }

    [Fact]
    public void The_file_node_reads_again_when_the_window_asks()
    {
        File.WriteAllText(File1, Style);
        using var node = new MapLibreStyleFileNode();
        var path = new VL.Lib.IO.Path(File1);
        var a = node.Update(path);
        Assert.Same(a, node.Update(path));
        Assert.Equal(Path.GetFullPath(File1), node.FilePath);
        node.RequestRead();
        var b = node.Update(path);
        Assert.NotSame(a, b);
        Assert.Same(b, node.Update(path));
        Assert.True(node.IsAlive);
        Assert.Same(node, MapLibreStyleFileNode.Latest);
    }

    [Fact]
    public void The_file_node_knows_a_path_that_does_not_exist_yet()
    {
        using var node = new MapLibreStyleFileNode();
        var missing = Path.Combine(_dir, "later.json");
        Assert.Null(node.Update(new VL.Lib.IO.Path(missing)));
        Assert.Equal(missing, node.FilePath);
        Assert.Null(node.Update(new VL.Lib.IO.Path(_dir)) is null ? node.FilePath : "folder");   // a folder is no file
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0.2, 0.6, 0.9)]
    [InlineData(0.5, 0.5, 0.5)]
    [InlineData(0, 0, 0)]
    public void Hsv_round_trips(double r, double g, double b)
    {
        var (h, s, v) = StyleEditorLayer.ToHsv(r, g, b);
        var (r2, g2, b2) = StyleEditorLayer.FromHsv(h, s, v);
        Assert.Equal(r, r2, 6); Assert.Equal(g, g2, 6); Assert.Equal(b, b2, 6);
    }

    // The window drawn offscreen, for a look without vvvv: %TEMP%\vlglobe-style-editor.png
    [Fact]
    public void The_window_draws_a_style_and_its_selected_layer()
    {
        File.WriteAllText(File1, Style);
        using var node = new MapLibreStyleFileNode();
        node.Update(new VL.Lib.IO.Path(File1));
        var window = new StyleEditorWindowNode();
        var layer = window.Update(null, out var title);
        Assert.Contains("style.json", title);

        using var surface = SKSurface.Create(new SKImageInfo(900, 560));
        var caller = CallerInfo.InRenderer(900, 560, surface.Canvas, null!, 1f);
        layer.Render(caller);
        // select "water" by a click on its row: rows start below the top bar and the filter row
        Click(layer, caller, 200, 34 + 28 + 22 * 1 + 11);
        layer.Render(caller);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "vlglobe-style-editor.png"), data.ToArray());

        // the picker shows water's colour: some pixel on the right half is it
        using var bitmap = SKBitmap.FromImage(image);
        var water = new SKColor(0xaa, 0xd3, 0xdf);
        bool found = false;
        for (int y = 0; y < 560 && !found; y += 2)
            for (int x = 450; x < 900 && !found; x += 2)
                found = bitmap.GetPixel(x, y) == water;
        Assert.True(found, "the selected layer's colour is shown");
    }

    static void Click(ILayer layer, CallerInfo caller, float x, float y)
    {
        var size = new global::Stride.Core.Mathematics.Vector2(900, 560);
        var none = VL.Lib.IO.Keys.None;
        layer.Notify(new VL.Lib.IO.Notifications.MouseMoveNotification(new(x, y), size, none, null!), caller);
        layer.Notify(new VL.Lib.IO.Notifications.MouseDownNotification(new(x, y), size, VL.Lib.IO.MouseButtons.Left, none, null!), caller);
        layer.Notify(new VL.Lib.IO.Notifications.MouseUpNotification(new(x, y), size, VL.Lib.IO.MouseButtons.Left, none, null!), caller);
    }
}
