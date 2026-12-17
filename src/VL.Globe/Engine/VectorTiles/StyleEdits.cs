using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace VL.Globe.Engine.VectorTiles;

// Changes to a MapLibre style's layers by id (2026-12-17, the style editor's first step, docs/DESIGN-STYLE-EDITOR.md):
// MapLibre GL JS's setLayoutProperty / setPaintProperty as values. A Set... node appends one edit to a MapLibreStyle;
// the edits are applied to the style's JSON where it is loaded (VectorTileService), so no node fetches anything.
// What an edit could not do (no such layer, no colour on a raster) is written back into it, for its node to show.

/// <summary>What an edit changes on the layers it matches.</summary>
internal enum StyleEditKind { Visible, Color, Width, Opacity }

/// <summary>One change to the layers whose id matches <see cref="Layer"/>: an id, or a prefix ending in '*'.</summary>
internal sealed class StyleEdit
{
    public StyleEdit(string layer, StyleEditKind kind, JsonNode value) { Layer = layer; Kind = kind; Value = value; }

    public string Layer { get; }
    public StyleEditKind Kind { get; }
    public JsonNode Value { get; }

    /// <summary>Empty when the last style it was applied to took it; else why not. Written by the loading thread.</summary>
    public volatile string Problem = "";

    internal bool Matches(string id)
        => Layer.EndsWith('*') ? id.StartsWith(Layer[..^1], StringComparison.Ordinal) : id == Layer;

    public override string ToString() => $"{Kind} {Layer} = {Value.ToJsonString()}";
}

internal static class StyleEdits
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    // the property each kind sets, by layer type; MapLibre's style specification names
    static readonly Dictionary<string, string[]> Colors = new()
    {
        ["fill"] = ["fill-color"], ["line"] = ["line-color"], ["circle"] = ["circle-color"],
        ["fill-extrusion"] = ["fill-extrusion-color"], ["symbol"] = ["text-color"], ["background"] = ["background-color"],
    };
    static readonly Dictionary<string, string[]> Opacities = new()
    {
        ["fill"] = ["fill-opacity"], ["line"] = ["line-opacity"], ["circle"] = ["circle-opacity"],
        ["fill-extrusion"] = ["fill-extrusion-opacity"], ["symbol"] = ["text-opacity", "icon-opacity"],
        ["background"] = ["background-opacity"], ["raster"] = ["raster-opacity"],
    };
    static readonly Dictionary<string, string[]> Widths = new() { ["line"] = ["line-width"] };

    internal static JsonNode Color(global::Stride.Core.Mathematics.Color4 c) => JsonValue.Create(Styling.GeometryStyle.Rgba(c))!;
    internal static JsonNode Number(float f) => JsonValue.Create(Math.Round((double)f, 4))!;
    internal static JsonNode Visibility(bool visible) => JsonValue.Create(visible ? "visible" : "none")!;

    /// <summary>The style with every edit applied in order; each edit's Problem says what it could not do.</summary>
    internal static byte[] Apply(byte[] styleJson, IReadOnlyList<StyleEdit> edits)
    {
        if (edits.Count == 0) return styleJson;
        var root = JsonNode.Parse(styleJson)!.AsObject();
        var layers = root["layers"] as JsonArray ?? new JsonArray();
        foreach (var edit in edits) edit.Problem = ApplyTo(layers, edit);
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    /// <summary>Applies one edit to a style's layers in place; returns what it could not do, empty when nothing.</summary>
    // shared by the Set... nodes and the Style Editor window, so both change a style the same way
    internal static string ApplyTo(JsonArray layers, StyleEdit edit)
    {
        int matched = 0;
        var refused = new List<string>();
        foreach (var layer in layers.OfType<JsonObject>())
        {
            var id = (string?)layer["id"] ?? "";
            if (!edit.Matches(id)) continue;
            matched++;
            var type = (string?)layer["type"] ?? "";
            if (edit.Kind == StyleEditKind.Visible)
            {
                Section(layer, "layout")["visibility"] = edit.Value.DeepClone();
                continue;
            }
            if (PropertiesOf(edit.Kind, type) is not { } properties) { refused.Add($"{id} ({type})"); continue; }
            var paint = Section(layer, "paint");
            foreach (var p in properties) paint[p] = edit.Value.DeepClone();
        }
        return matched == 0 ? $"no layer '{edit.Layer}' in the style"
            : refused.Count == matched ? $"no {What(edit.Kind)} on {string.Join(", ", refused.Take(3))}{(refused.Count > 3 ? " ..." : "")}"
            : "";
    }

    /// <summary>The paint properties an edit of this kind sets on a layer of this type; null for none.</summary>
    internal static string[]? PropertiesOf(StyleEditKind kind, string layerType)
    {
        if (kind == StyleEditKind.Visible) return null;
        var table = kind switch { StyleEditKind.Color => Colors, StyleEditKind.Opacity => Opacities, _ => Widths };
        return table.TryGetValue(layerType, out var properties) ? properties : null;
    }

    /// <summary>The ids and types of a style's layers, in drawing order.</summary>
    internal static IReadOnlyList<(string Id, string Type)> Layers(byte[] styleJson)
        => (JsonNode.Parse(styleJson)?["layers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(l => ((string?)l["id"] ?? "", (string?)l["type"] ?? "")).ToList();

    static string What(StyleEditKind kind) => kind switch
    {
        StyleEditKind.Color => "colour", StyleEditKind.Opacity => "opacity", StyleEditKind.Width => "width", _ => "visibility",
    };

    static JsonObject Section(JsonObject layer, string name)
    {
        if (layer[name] is JsonObject o) return o;
        var created = new JsonObject();
        layer[name] = created;
        return created;
    }
}
