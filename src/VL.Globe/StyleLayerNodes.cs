using System;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Globe.Engine.VectorTiles;

namespace VL.Globe;

// The style editor's first step (2026-12-17, docs/DESIGN-STYLE-EDITOR.md): change a MapLibre style's layers by id,
// as MapLibre GL JS's setLayoutProperty('visibility') and setPaintProperty do. One node per property, so a value
// always applies and nothing needs an "unset" - chain them: MapLibreStyle -> SetLayerColor -> SetLayerVisible -> VectorTiles.
//
// Process nodes, not static ones: each hands out the SAME style while nothing changed (VL's change detection is
// identity, and VectorTiles reloads on a new style). A layer id that is not in the style is known only once
// VectorTiles has loaded it; the edit carries the answer back and this node shows it.

/// <summary>Shared by the Set... nodes: a new style when the input or the value changes, its problem on the node.</summary>
internal sealed class StyleLayerSetter : IDisposable
{
    readonly NodeWarning _warning;
    MapLibreStyle? _input, _output;
    string _layer = "\0";
    string _value = "";
    StyleEdit? _edit;

    internal StyleLayerSetter(NodeContext? context) => _warning = new NodeWarning(context);

    internal MapLibreStyle? Set(MapLibreStyle? input, string? layerId, StyleEditKind kind, System.Text.Json.Nodes.JsonNode value,
        out bool success, out string errorMessage)
    {
        layerId = (layerId ?? "").Trim();
        var text = value.ToJsonString();
        if (!ReferenceEquals(input, _input) || layerId != _layer || text != _value)
        {
            _input = input;
            _layer = layerId;
            _value = text;
            _edit = input is null || layerId.Length == 0 ? null : new StyleEdit(layerId, kind, value);
            _output = _edit is null ? input : input!.With(_edit);
        }
        Outcome.Set(_warning.Show(_edit?.Problem ?? ""), out success, out errorMessage);
        return _output;
    }

    public void Dispose() => _warning.Dispose();
}

/// <summary>Shows or hides the layers of a MapLibre style with an id.</summary>
/// <remarks>Layer ID ending in * matches every id that starts so (road_*). The ids are in the style, or in Maputnik.</remarks>
[ProcessNode(Name = "SetLayerVisible", Category = "Globe.Styles")]
public sealed class SetLayerVisibleNode : IDisposable
{
    readonly StyleLayerSetter _set;
    public SetLayerVisibleNode(NodeContext nodeContext) => _set = new StyleLayerSetter(nodeContext);
    internal SetLayerVisibleNode() => _set = new StyleLayerSetter(null);
    public void Dispose() => _set.Dispose();

    /// <param name="input">From MapLibreStyle (URL) or (File), or another Set... node.</param>
    /// <param name="layerId">A layer's id in the style; ending in * every layer whose id starts so.</param>
    /// <param name="visible">Off hides the layers.</param>
    /// <param name="success">False when the style has no such layer.</param>
    /// <param name="errorMessage">What could not be changed; empty when everything could.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update(out bool success, out string errorMessage,
        MapLibreStyle? input = null, [Pin(Name = "Layer ID")] string layerId = "", bool visible = true)
        => _set.Set(input, layerId, StyleEditKind.Visible, StyleEdits.Visibility(visible), out success, out errorMessage);
}

/// <summary>Gives the layers of a MapLibre style with an id one colour.</summary>
/// <remarks>Fills, lines, circles, 3D buildings, text and the background. Layer ID ending in * matches every id that starts so.</remarks>
[ProcessNode(Name = "SetLayerColor", Category = "Globe.Styles")]
public sealed class SetLayerColorNode : IDisposable
{
    readonly StyleLayerSetter _set;
    public SetLayerColorNode(NodeContext nodeContext) => _set = new StyleLayerSetter(nodeContext);
    internal SetLayerColorNode() => _set = new StyleLayerSetter(null);
    public void Dispose() => _set.Dispose();

    /// <param name="input">From MapLibreStyle (URL) or (File), or another Set... node.</param>
    /// <param name="layerId">A layer's id in the style; ending in * every layer whose id starts so.</param>
    /// <param name="color">The colour, its alpha included. Unconnected: red.</param>
    /// <param name="success">False when the style has no such layer, or none of them takes a colour.</param>
    /// <param name="errorMessage">What could not be changed; empty when everything could.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update(out bool success, out string errorMessage,
        MapLibreStyle? input = null, [Pin(Name = "Layer ID")] string layerId = "", Color4? color = null)
        => _set.Set(input, layerId, StyleEditKind.Color, StyleEdits.Color(color ?? new Color4(1, 0, 0, 1)), out success, out errorMessage);
}

/// <summary>Sets the line width of the layers of a MapLibre style with an id, in pixels.</summary>
/// <remarks>Line layers only. Layer ID ending in * matches every id that starts so.</remarks>
[ProcessNode(Name = "SetLayerWidth", Category = "Globe.Styles")]
public sealed class SetLayerWidthNode : IDisposable
{
    readonly StyleLayerSetter _set;
    public SetLayerWidthNode(NodeContext nodeContext) => _set = new StyleLayerSetter(nodeContext);
    internal SetLayerWidthNode() => _set = new StyleLayerSetter(null);
    public void Dispose() => _set.Dispose();

    /// <param name="input">From MapLibreStyle (URL) or (File), or another Set... node.</param>
    /// <param name="layerId">A layer's id in the style; ending in * every layer whose id starts so.</param>
    /// <param name="width">Pixels, at every zoom.</param>
    /// <param name="success">False when the style has no such layer, or none of them is a line.</param>
    /// <param name="errorMessage">What could not be changed; empty when everything could.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update(out bool success, out string errorMessage,
        MapLibreStyle? input = null, [Pin(Name = "Layer ID")] string layerId = "", float width = 2f)
        => _set.Set(input, layerId, StyleEditKind.Width, StyleEdits.Number(Math.Max(0, width)), out success, out errorMessage);
}

/// <summary>Sets the opacity of the layers of a MapLibre style with an id: 0 invisible, 1 opaque.</summary>
/// <remarks>Every layer type; text and icons together. Layer ID ending in * matches every id that starts so.</remarks>
[ProcessNode(Name = "SetLayerOpacity", Category = "Globe.Styles")]
public sealed class SetLayerOpacityNode : IDisposable
{
    readonly StyleLayerSetter _set;
    public SetLayerOpacityNode(NodeContext nodeContext) => _set = new StyleLayerSetter(nodeContext);
    internal SetLayerOpacityNode() => _set = new StyleLayerSetter(null);
    public void Dispose() => _set.Dispose();

    /// <param name="input">From MapLibreStyle (URL) or (File), or another Set... node.</param>
    /// <param name="layerId">A layer's id in the style; ending in * every layer whose id starts so.</param>
    /// <param name="opacity">0 to 1.</param>
    /// <param name="success">False when the style has no such layer.</param>
    /// <param name="errorMessage">What could not be changed; empty when everything could.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle? Update(out bool success, out string errorMessage,
        MapLibreStyle? input = null, [Pin(Name = "Layer ID")] string layerId = "", float opacity = 1f)
        => _set.Set(input, layerId, StyleEditKind.Opacity, StyleEdits.Number(Math.Clamp(opacity, 0, 1)), out success, out errorMessage);
}
