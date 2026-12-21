using System;
using System.IO;
using System.Linq;
using VL.Core.Import;
using VLPath = VL.Lib.IO.Path;

namespace VL.Globe;

// A style is a value made by its own node, as a texture is made by FileTexture: VectorTiles draws it,
// and nodes that change a style (one day) take one and give one. Reading again makes a new value, and
// VectorTiles starts over on a new value - VL's change detection is object identity. Nothing here
// fetches: VectorTiles reads the style while its Enabled is on.

/// <summary>A MapLibre style, from MapLibreStyle (URL) or MapLibreStyle (File), for VectorTiles.</summary>
public sealed class MapLibreStyle
{
    internal MapLibreStyle(string source) : this(source, Array.Empty<Engine.VectorTiles.StyleEdit>(), null) { }

    MapLibreStyle(string source, System.Collections.Generic.IReadOnlyList<Engine.VectorTiles.StyleEdit> edits, MapLibreStyle? read)
    {
        Source = source;
        Edits = edits;
        Read = read ?? this;
    }

    // the value its reader made: styles of one Read differ only by their edits, and share the fetched JSON
    // (a Read again is a new value and must load the file again - the Maputnik loop)
    internal MapLibreStyle Read { get; }

    /// <summary>The style's URL, or the full path of its file.</summary>
    internal string Source { get; }

    // the Set... nodes' changes, applied in order where the style is loaded (2026-12-17); never changed once made
    internal System.Collections.Generic.IReadOnlyList<Engine.VectorTiles.StyleEdit> Edits { get; }

    /// <summary>This style with one more change.</summary>
    internal MapLibreStyle With(Engine.VectorTiles.StyleEdit edit) => new(Source, Edits.Append(edit).ToArray(), Read);

    public override string ToString() => Edits.Count == 0 ? Source : $"{Source} + {Edits.Count} changes";
}

/// <summary>A MapLibre style on the web, for VectorTiles.</summary>
/// <remarks>VectorTiles fetches it while its Enabled is on.</remarks>
[ProcessNode(Name = "MapLibreStyle (URL)", Category = "Globe.Styles")]
public sealed class MapLibreStyleUrlNode
{
    MapLibreStyle? _style;

    /// <param name="url">The style's address; OpenFreeMap's Liberty by default.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update([Pin(Name = "URL")] string url = "https://tiles.openfreemap.org/styles/liberty")
    {
        url = (url ?? "").Trim();
        if (url.Length == 0) return _style = null;
        if (_style?.Source != url) _style = new MapLibreStyle(url);
        return _style;
    }
}

/// <summary>VectorTiles' own style: OpenFreeMap's Liberty, the OpenStreetMap look, built into VL.Globe.</summary>
/// <remarks>What VectorTiles draws with no Style; take it here to change its layers with the Set... nodes.</remarks>
// 2026-12-17: the default style as a value, so SetLayerVisible and the others can start from it
[ProcessNode(Name = "MapLibreStyle (Default)", Category = "Globe.Styles")]
public sealed class MapLibreStyleDefaultNode
{
    internal static readonly MapLibreStyle Liberty = new(Engine.VectorTiles.VectorTilesStyles.DefaultStyleName);

    [return: Pin(Name = "Output")]
    public MapLibreStyle Update() => Liberty;
}

/// <summary>A MapLibre style in a .json file, for VectorTiles.</summary>
/// <remarks>To change a style in a window use StyleEditor; for the rest open the file in Maputnik (maplibre.org/maputnik), save, press Read.</remarks>
// 2026-12-17 to 21 the Style Editor window edited the file of this node when selected (Ctrl+Shift+M); since 2026-12-21
// the editor is a node of its own, StyleEditor, and this one only reads.
[ProcessNode(Name = "MapLibreStyle (File)", Category = "Globe.Styles")]
public sealed class MapLibreStyleFileNode
{
    MapLibreStyle? _style;
    bool _lastRead;

    // Read as vvvv's FileReader and VL.OpenStreetMap's ReadOSM name it, on its rising edge only
    /// <param name="path">A style .json file.</param>
    /// <param name="read">Reads the file again, as after it was edited and saved.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update(VLPath? path = null, bool read = false)
    {
        var p = path?.Value ?? "";
        bool pressed = read && !_lastRead;
        _lastRead = read;
        // an empty Path IOBox gives the document's folder: no file, no style
        if (p.Length == 0 || (pressed || _style?.Source != p) && !File.Exists(p)) return _style = null;
        if (pressed || _style?.Source != p) _style = new MapLibreStyle(p);
        return _style;
    }
}
