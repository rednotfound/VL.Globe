using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using VL.Globe.Engine.Styling;

namespace VL.Globe.Engine.VectorTiles;

// VectorTiles as a source and an optional style (the user, 2026-12-17, docs/DESIGN-NODES-2.md): the style
// VectorTiles draws when none is connected, and a style's vector sources replaced by the URL pin.
//
// Without a style the tiles are drawn as every library that takes a bare source does - QGIS ("identical symbol
// ... based on geometry type"), OpenLayers (its default fill and stroke), ArcGIS ("rendered using a default
// style"): fills, lines and points of EVERY source layer in one VectorStyle. "Every source layer" is the
// source-layer "*" (VectorBucket, VectorPicking), because a bare {z}/{x}/{y} template names none.
internal static class VectorTilesStyles
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>OpenFreeMap's planet: OpenStreetMap in the OpenMapTiles schema, keyless; the source when nothing else is given.</summary>
    internal const string DefaultSource = "https://tiles.openfreemap.org/planet";

    /// <summary>The zoom a {z}/{x}/{y} template is read up to (finer is drawn from it), as OpenMapTiles and Shortbread end at 14.</summary>
    internal const int TemplateMaxZoom = 14;

    /// <summary>How a bare source is drawn when no VectorStyle is connected: light land, grey lines.</summary>
    internal static readonly GlobeVectorStyle Plain = new(new global::Stride.Core.Mathematics.Color4(0.93f, 0.92f, 0.88f, 1f), new global::Stride.Core.Mathematics.Color4(0.45f, 0.45f, 0.45f, 1f), 1f);

    /// <summary>True for a tile address with {z}, {x} and {y}; otherwise the address of a TileJSON.</summary>
    internal static bool IsTemplate(string url) => url.Contains("{z}", StringComparison.Ordinal);

    // The default style (2026-12-17, the user: "一份默认的 style...给所有的 Vector Tiles 来通用", OpenStreetMap's look).
    // OSM's own website map (OpenStreetMap Carto) is raster only; its vector counterpart in the OSM look is OSM
    // Liberty, here as OpenFreeMap's Liberty - the style the help used. It reads OpenMapTiles' schema.
    internal const string DefaultStyleName = "default:liberty";

    /// <summary>True once decoded tiles have shown layers and none is one the style reads.</summary>
    internal static bool OtherSchema(MapStyleDocument style, out IReadOnlyCollection<string> seen)
    {
        var (names, tiles) = style.SourceLayersSeen;
        seen = names;
        if (tiles == 0) return false;
        var read = new HashSet<string>(style.Layers.Select(l => l.SourceLayer).OfType<string>());
        return !names.Any(read.Contains);
    }

    /// <summary>OpenFreeMap's Liberty style, embedded in the assembly.</summary>
    internal static byte[] DefaultStyle()
    {
        using var s = typeof(VectorTilesStyles).Assembly.GetManifestResourceStream("VL.Globe.Styles.liberty.json")
            ?? throw new InvalidOperationException("the default style is missing from VL.Globe.dll");
        using var m = new System.IO.MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>A MapLibre vector source for <paramref name="url"/>: a TileJSON's address, or a template.</summary>
    internal static JsonObject Source(string url)
        => IsTemplate(url)
            ? new JsonObject { ["type"] = "vector", ["tiles"] = new JsonArray(url), ["maxzoom"] = TemplateMaxZoom }
            : new JsonObject { ["type"] = "vector", ["url"] = url };

    /// <summary>A style drawing every source layer of <paramref name="url"/> in <paramref name="style"/>.</summary>
    internal static byte[] PlainStyle(string url, GlobeVectorStyle style)
    {
        string fill = GeometryStyle.Rgba(style.FillColor), line = GeometryStyle.Rgba(style.LineColor);
        string width = style.LineWidth.ToString(C), radius = Math.Max(2, style.LineWidth * 2).ToString(C);
        var root = new JsonObject
        {
            ["version"] = 8,
            ["sources"] = new JsonObject { ["tiles"] = Source(url) },
            ["layers"] = JsonNode.Parse($$$"""
            [
              {"id":"fill","type":"fill","source":"tiles","source-layer":"*","filter":["==",["geometry-type"],"Polygon"],"paint":{"fill-color":"{{{fill}}}","fill-antialias":false}},
              {"id":"line","type":"line","source":"tiles","source-layer":"*","filter":["!=",["geometry-type"],"Point"],"paint":{"line-color":"{{{line}}}","line-width":{{{width}}}{{{GeometryStyle.LineDashJson(style)}}}},"layout":{{{{GeometryStyle.LineLook(style)}}}}},
              {"id":"point","type":"circle","source":"tiles","source-layer":"*","filter":["==",["geometry-type"],"Point"],"paint":{"circle-color":"{{{line}}}","circle-radius":{{{radius}}}}}
            ]
            """),
        };
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    /// <summary>The style with every vector source replaced by <paramref name="url"/> (a TileJSON's address or a template).</summary>
    internal static byte[] ReplaceVectorSources(byte[] styleJson, string url)
    {
        if (JsonNode.Parse(styleJson) is not JsonObject root || root["sources"] is not JsonObject sources) return styleJson;
        foreach (var name in new System.Collections.Generic.List<string>(SourceNames(sources)))
            if (sources[name] is JsonObject s && (string?)s["type"] == "vector")
            {
                var replaced = Source(url);
                // the credit is the new source's (its TileJSON's), not the replaced one's
                sources[name] = replaced;
            }
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    static System.Collections.Generic.IEnumerable<string> SourceNames(JsonObject sources)
    {
        foreach (var kv in sources) yield return kv.Key;
    }
}
