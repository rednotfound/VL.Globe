using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VL.Globe.Engine.Styling;

namespace VL.Globe.Engine.VectorTiles;

// The Style Editor window's model (2026-12-17, docs/DESIGN-STYLE-EDITOR.md step 2): a MapLibre style file,
// changed by the same edits as the Set... nodes (StyleEdits.ApplyTo) and written back to the file, so the
// file stays the one place the look is kept - the same file Maputnik opens. No Skia here: the window
// (StyleEditorLayer) draws what this says, and the tests drive this directly.
//
// Undo and redo keep whole documents: a style is ~100 KB and a session makes tens of changes.
// A change on disk from elsewhere (Maputnik saved) is taken as it is, and the history starts again,
// as GeometryEditor does with a WKT typed into its pin.

/// <summary>What the window shows of one layer.</summary>
internal sealed record StyleLayerInfo(
    string Id, string Type, string? SourceLayer, bool Visible,
    StyleColor? Color, bool ColorIsExpression,
    double? Width, bool WidthIsExpression,
    double? Opacity, bool OpacityIsExpression)
{
    public bool HasColor => StyleEdits.PropertiesOf(StyleEditKind.Color, Type) is not null;
    public bool HasWidth => StyleEdits.PropertiesOf(StyleEditKind.Width, Type) is not null;
    public bool HasOpacity => StyleEdits.PropertiesOf(StyleEditKind.Opacity, Type) is not null;
}

internal sealed class StyleFileSession
{
    static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        // names in any script stay readable in the file, as Maputnik writes them
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    readonly List<string> _undo = new(), _redo = new();
    JsonObject? _root;
    DateTime _stamp;

    bool _onDisk;   // the style shown is the file's (else the default, not written yet)

    public StyleFileSession(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Reload();
    }

    public string Path { get; }

    /// <summary>Why the file cannot be edited (missing, not JSON, no layers); null when it can.</summary>
    public string? Problem { get; private set; }

    public bool Exists => File.Exists(Path);

    public IReadOnlyList<StyleLayerInfo> Layers { get; private set; } = Array.Empty<StyleLayerInfo>();

    /// <summary>Counts every change written, for the window and the node to notice.</summary>
    public int Version { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Reads the file again and forgets the history.</summary>
    public void Reload()
    {
        _undo.Clear();
        _redo.Clear();
        _root = null;
        Layers = Array.Empty<StyleLayerInfo>();
        try
        {
            _onDisk = File.Exists(Path);
            if (!_onDisk)
            {
                // 2026-12-21: no file yet is the default style, written with the first change (StyleEditor)
                _root = JsonNode.Parse(VectorTilesStyles.DefaultStyle())!.AsObject();
                Problem = null;
                Describe();
                return;
            }
            _stamp = File.GetLastWriteTimeUtc(Path);
            if (JsonNode.Parse(File.ReadAllBytes(Path)) is not JsonObject root) { Problem = "not a style: no JSON object"; return; }
            if (root["layers"] is not JsonArray) { Problem = "not a style: no layers"; return; }
            _root = root;
            Problem = null;
            Describe();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Problem = e.Message;
        }
    }

    /// <summary>True when the file was written by someone else since this session read or wrote it.</summary>
    public bool ChangedOnDisk()
    {
        try
        {
            var exists = File.Exists(Path);
            if (!exists) return _onDisk;   // deleted after it was read or written
            return !_onDisk || _root is null || File.GetLastWriteTimeUtc(Path) != _stamp;
        }
        catch (IOException) { return false; }
    }

    /// <summary>Applies one change to the style and writes the file; returns what it could not do, empty when nothing.</summary>
    public string Apply(StyleEdit edit)
    {
        if (_root is null) return Problem ?? "no style";
        var before = _root.ToJsonString();
        var problem = StyleEdits.ApplyTo((JsonArray)_root["layers"]!, edit);
        var after = _root.ToJsonString();
        if (after == before) return problem;
        _undo.Add(before);
        _redo.Clear();
        Write();
        return problem;
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    void Step(List<string> from, List<string> to)
    {
        if (_root is null || from.Count == 0) return;
        to.Add(_root.ToJsonString());
        _root = JsonNode.Parse(from[^1])!.AsObject();
        from.RemoveAt(from.Count - 1);
        Write();
    }

    /// <summary>Writes VectorTiles' default style (OpenFreeMap's Liberty) to a new file, to edit it.</summary>
    public static void CreateFromDefault(string path)
    {
        var root = JsonNode.Parse(VectorTilesStyles.DefaultStyle())!;
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        WriteAtomically(path, root);
    }

    void Write()
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (dir is not null) Directory.CreateDirectory(dir);
        WriteAtomically(Path, _root!);
        _onDisk = true;
        _stamp = File.GetLastWriteTimeUtc(Path);
        Version++;
        Describe();
    }

    // through a temporary file beside it: a reader (VectorTiles, Maputnik) never sees half a style
    static void WriteAtomically(string path, JsonNode root)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(Indented) + "\n");
        File.Move(temp, path, overwrite: true);
    }

    void Describe()
    {
        var list = new List<StyleLayerInfo>();
        foreach (var layer in ((JsonArray)_root!["layers"]!).OfType<JsonObject>())
        {
            var type = (string?)layer["type"] ?? "";
            var paint = layer["paint"] as JsonObject;
            JsonNode? First(StyleEditKind kind)
                => StyleEdits.PropertiesOf(kind, type) is { } names ? names.Select(n => paint?[n]).FirstOrDefault(v => v is not null) : null;

            var colour = First(StyleEditKind.Color);
            var width = First(StyleEditKind.Width);
            var opacity = First(StyleEditKind.Opacity);
            list.Add(new StyleLayerInfo(
                (string?)layer["id"] ?? "", type, (string?)layer["source-layer"],
                (layer["layout"] as JsonObject)?["visibility"] is not JsonValue v || (string?)v != "none",
                colour is JsonValue cv && cv.TryGetValue(out string? cs) ? StyleColor.Parse(cs) : null, colour is JsonObject or JsonArray,
                Number(width), width is JsonObject or JsonArray,
                Number(opacity), opacity is JsonObject or JsonArray));
        }
        Layers = list;
    }

    static double? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : null;
}
