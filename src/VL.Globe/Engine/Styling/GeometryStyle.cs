using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NetTopologySuite.Geometries;
using Color4 = Stride.Core.Mathematics.Color4;

namespace VL.Globe.Engine.Styling;

// Shapes over vector tiles (2026-11-23, the user: "测试geometry是否能够顺利地放在vector tiles上"). Draped
// shapes are drawn into the tiles' overlays, and the GPU's vector tiles draw above every tile - so a
// Geometry or FeatureLayer after a VectorTiles layer vanished under its land and buildings. Those layers
// now go the GPU's way too: one MapLibre style a layer, its shapes an inline GeoJSON source, a fill, a
// line and a circle layer in its VectorStyle - drawn after the vector tiles, in Group order, with the
// same lines and antialiasing.
internal static class GeometryStyle
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>A MapLibre style drawing <paramref name="geometries"/> (longitude, latitude) in <paramref name="style"/>, or each in its own look.</summary>
    // looks (a data-driven style, docs/DESIGN-GIS-1.md section 5): one for each geometry, written into its properties -
    // f fill, l line colour, w line width, r a point's radius, h an extruded polygon's height - and read back by the
    // paint with ["get", ...], which the GPU draws per feature (VectorBucket's ColorPerFeature, WidthPerFeature).
    public static string Json(IReadOnlyList<Geometry> geometries, GlobeVectorStyle style, IReadOnlyList<FeatureLook>? looks = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"version\":8,\"sources\":{\"shapes\":{\"type\":\"geojson\",\"data\":{\"type\":\"FeatureCollection\",\"features\":[");
        bool first = true, extruded = false;
        for (int i = 0; i < geometries.Count; i++)
        {
            var g = geometries[i];
            if (g is null || g.IsEmpty) continue;
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"type\":\"Feature\",\"properties\":{");
            if (looks is not null && i < looks.Count)
            {
                var k = looks[i];
                // with StyleByGeometry, the point's marker or icon is its Point style's
                var st = style.ByGeometry?.For(g) ?? style;
                sb.Append("\"f\":\"").Append(Rgba(k.Fill)).Append("\",\"l\":\"").Append(Rgba(k.Line))
                  .Append("\",\"w\":").Append(Math.Max(0, k.Width).ToString("R", C))
                  .Append(",\"r\":").Append((st.Marker is not null && k.Size > 0 ? k.Size / 2 : Math.Max(2, k.Width * 2)).ToString("R", C));
                if (st.Icon is { } icon)
                {
                    var (ox, oy) = IconOffset(icon, k.Size);
                    sb.Append(",\"s\":").Append(Math.Max(0, k.Size).ToString("R", C))
                      .Append(",\"o\":[").Append(ox.ToString("R", C)).Append(',').Append(oy.ToString("R", C)).Append(']');
                }
                if (k.Text is { Length: > 0 } text) { sb.Append(",\"t\":"); JsonString(sb, text); }
                if (k.Height is { } h) { sb.Append(",\"h\":").Append(Math.Max(0, h).ToString("R", C)); extruded = true; }
            }
            sb.Append("},\"geometry\":");
            Write(sb, g);
            sb.Append('}');
        }
        sb.Append("]}}},\"layers\":[");
        if (looks is not null && style.ByGeometry is { } bg)
        {
            // StyleByGeometry: each kind's layers, filtered to that kind - polygons under lines under points (the answers
            // of 2026-12-25), as a MapLibre basemap orders them - then the labels of a LabelStyle round it all
            var parts = new List<string>();
            if (bg.Polygon is { } polygon) parts.Add(KindLayers("Polygon", "polygon", polygon, extruded));
            if (bg.Line is { } lines) parts.Add(KindLayers("LineString", "line", lines, false));
            if (bg.Point is { } point) parts.Add(KindLayers("Point", "point", point, false));
            parts.Add(LabelLayers("shapes", style).TrimStart(','));
            sb.Append(string.Join(",", parts.Where(p => p.Length > 0))).Append("]}");
            return sb.ToString();
        }
        if (looks is not null)
        {
            Layers(sb, extruded, style.Fade, LineLook(style), LineDashJson(style));
            sb.Append(PointLayer("shapes", "", style, true)).Append(LabelLayers("shapes", style)).Append("]}");
            return sb.ToString();
        }
        string fill = Rgba(style.FillColor), line = Rgba(style.LineColor);
        string width = style.LineWidth.ToString(C);
        sb.Append($"{{\"id\":\"fill\",\"type\":\"fill\",\"source\":\"shapes\",\"filter\":[\"==\",[\"geometry-type\"],\"Polygon\"],\"paint\":{{\"fill-color\":\"{fill}\",\"fill-antialias\":false}}}},");
        sb.Append($"{{\"id\":\"line\",\"type\":\"line\",\"source\":\"shapes\",\"filter\":[\"!=\",[\"geometry-type\"],\"Point\"],\"paint\":{{\"line-color\":\"{line}\",\"line-width\":{width}{LineDashJson(style)}}},\"layout\":{{{LineLook(style)}}}}},");
        sb.Append(PointLayer("shapes", "", style, false));
        sb.Append("]}");
        return sb.ToString();
    }

    // A data-driven style's layers: the same three as a plain one with the paint read from each feature; with heights,
    // polygons as fill-extrusion instead of a fill and its outline (MapLibre's buildings: fill-extrusion has no outline,
    // and its opacity is the layer's only - the fill colour is drawn opaque, faded by the layer's Opacity).
    // One kind's layers of a StyleByGeometry: the style's own data-driven layers, each id prefixed and each filter narrowed to
    // the kind; a layer only for another kind (a point layer of the Polygon style) left out.
    static string KindLayers(string type, string prefix, GlobeVectorStyle style, bool extruded)
    {
        var sb = new StringBuilder("[");
        Layers(sb, extruded, style.Fade, LineLook(style), LineDashJson(style));
        sb.Append(PointLayer("shapes", "", style, true)).Append(LabelLayers("shapes", style)).Append(']');
        var kept = new List<string>();
        foreach (var node in System.Text.Json.Nodes.JsonNode.Parse(sb.ToString())!.AsArray())
        {
            var layer = node!.AsObject();
            var filter = layer["filter"];
            if (filter is System.Text.Json.Nodes.JsonArray { Count: 3 } f && (string?)f[0] == "==" && f[2]?.GetValue<string>() is { } only
                && only != type && only != "none") continue;
            layer["id"] = prefix + "-" + (string?)layer["id"];
            var kind = new System.Text.Json.Nodes.JsonArray("==", new System.Text.Json.Nodes.JsonArray("geometry-type"), type);
            layer["filter"] = filter is null ? kind : new System.Text.Json.Nodes.JsonArray("all", filter.DeepClone(), kind);
            kept.Add(layer.ToJsonString());
        }
        return string.Join(",", kept);
    }

    // VectorStyle's Line Cap and Line Join as MapLibre's layout, its Line Dash as line-dasharray (docs/DESIGN-DATAVIZ.md 3c)
    internal static string LineLook(GlobeVectorStyle style)
    {
        string cap = style.LineCap switch { SkiaSharp.SKStrokeCap.Round => "round", SkiaSharp.SKStrokeCap.Square => "square", _ => "butt" };
        string join = style.LineJoin switch { SkiaSharp.SKStrokeJoin.Miter => "miter", SkiaSharp.SKStrokeJoin.Bevel => "bevel", _ => "round" };
        return $"\"line-join\":\"{join}\",\"line-cap\":\"{cap}\"";
    }

    internal static string LineDashJson(GlobeVectorStyle style)
        => style.LineDash.Count == 0 ? "" : ",\"line-dasharray\":[" + string.Join(",", style.LineDash.Select(d => d.ToString("R", C))) + "]";

    static void Layers(StringBuilder sb, bool extruded, float fade, string lineLook, string dash)
    {
        if (extruded)
            sb.Append("{\"id\":\"extrusion\",\"type\":\"fill-extrusion\",\"source\":\"shapes\",\"filter\":[\"==\",[\"geometry-type\"],\"Polygon\"],")
              .Append("\"paint\":{\"fill-extrusion-color\":[\"get\",\"f\"],\"fill-extrusion-height\":[\"get\",\"h\"],\"fill-extrusion-opacity\":")
              .Append(Math.Clamp(fade, 0, 1).ToString("R", C)).Append("}},");
        else
            sb.Append("{\"id\":\"fill\",\"type\":\"fill\",\"source\":\"shapes\",\"filter\":[\"==\",[\"geometry-type\"],\"Polygon\"],\"paint\":{\"fill-color\":[\"get\",\"f\"],\"fill-antialias\":false}},");
        string lines = extruded ? "[\"==\",[\"geometry-type\"],\"LineString\"]" : "[\"!=\",[\"geometry-type\"],\"Point\"]";
        sb.Append("{\"id\":\"line\",\"type\":\"line\",\"source\":\"shapes\",\"filter\":").Append(lines)
          .Append(",\"paint\":{\"line-color\":[\"get\",\"l\"],\"line-width\":[\"get\",\"w\"]").Append(dash).Append("},\"layout\":{").Append(lineLook).Append("}},");
    }

    // The points: small circles in the line colour, or MarkerStyle's marker (docs/DESIGN-DATAVIZ.md 3c) - MapLibre's circle
    // with its fill, stroke and radius (half the size), kept the same size on screen at any tilt (circle-pitch-scale
    // viewport: the user, 2026-12-23, a marker is screen pixels); the shape and its rotation, which MapLibre's circle
    // has not, in the layer's metadata, which the spec leaves to the style's author (read by GpuStyleLayer.CircleOf).
    // perFeature: the paint read from each feature's f, l, w, r.
    internal static string PointLayer(string source, string sourceLayer, GlobeVectorStyle style, bool perFeature)
    {
        string layer = sourceLayer.Length == 0 ? "" : $",\"source-layer\":\"{sourceLayer}\"";
        if (style.Icon is { } icon) return IconLayer(source, layer, icon, style.Fade, perFeature, style.Label);
        var m = style.Marker;
        string paint = m is null
            ? perFeature ? "\"circle-color\":[\"get\",\"l\"],\"circle-radius\":[\"get\",\"r\"]"
                : $"\"circle-color\":\"{Rgba(style.LineColor)}\",\"circle-radius\":{Math.Max(2, style.LineWidth * 2).ToString(C)}"
            : (perFeature
                ? "\"circle-color\":[\"get\",\"f\"],\"circle-radius\":[\"get\",\"r\"],\"circle-stroke-color\":[\"get\",\"l\"],\"circle-stroke-width\":[\"get\",\"w\"]"
                : $"\"circle-color\":\"{Rgba(m.FillColor)}\",\"circle-radius\":{(m.Size / 2).ToString("R", C)},\"circle-stroke-color\":\"{Rgba(m.OutlineColor)}\",\"circle-stroke-width\":{m.OutlineWidth.ToString("R", C)}")
              + ",\"circle-pitch-scale\":\"viewport\"";
        string meta = m is null ? "" : $",\"metadata\":{{\"vl-globe:marker\":\"{m.Shape.ToString().ToLowerInvariant()}\",\"vl-globe:rotation\":{m.Rotation.ToString("R", C)}}}";
        return $"{{\"id\":\"point\",\"type\":\"circle\",\"source\":\"{source}\"{layer},\"filter\":[\"==\",[\"geometry-type\"],\"Point\"],\"paint\":{{{paint}}}{meta}}}";
    }

    /// <summary>The name IconStyle's picture has in the style's images (GL JS's map.addImage).</summary>
    internal const string IconName = "vl-globe:icon";

    // IconStyle (docs/DESIGN-DATAVIZ.md 3c, the answers of 2026-12-25): MapLibre's symbol layer with the picture added to the
    // style's images, facing the screen (rotation and pitch alignment viewport). icon-offset is in the icon's units - the
    // style spec: "Each component is multiplied by the value of icon-size to obtain the final offset in pixels" - so the
    // pixels of Offset are divided by the size, and its y turned (the spec: "Positive values indicate right and down"; y
    // is up in this library). Allow Overlap is both icon-allow-overlap and icon-ignore-placement: shown always and hiding
    // nothing (as asked). No picture: a layer that matches no feature (the layer's Error Message says why).
    // perFeature: the size and offset read from each feature's s and o.
    static string IconLayer(string source, string sourceLayer, GlobeIconStyle icon, float fade, bool perFeature, GlobeLabelStyle? label = null)
    {
        if (icon.Image is null)
            return $"{{\"id\":\"point\",\"type\":\"circle\",\"source\":\"{source}\"{sourceLayer},\"filter\":[\"==\",[\"geometry-type\"],\"none\"]}}";
        var (ox, oy) = IconOffset(icon, icon.Size);
        string size = perFeature ? "[\"get\",\"s\"]" : icon.Size.ToString("R", C);
        string offset = perFeature ? "[\"get\",\"o\"]" : $"[{ox.ToString("R", C)},{oy.ToString("R", C)}]";
        string overlap = icon.AllowOverlap ? "true" : "false";
        return $"{{\"id\":\"point\",\"type\":\"symbol\",\"source\":\"{source}\"{sourceLayer},\"filter\":[\"==\",[\"geometry-type\"],\"Point\"],"
            + $"\"layout\":{{\"icon-image\":\"{IconName}\",\"icon-size\":{size},\"icon-rotate\":{(icon.Rotation * 360.0).ToString("R", C)},"
            + $"\"icon-anchor\":\"{Anchor(icon.Anchor)}\",\"icon-offset\":{offset},\"icon-allow-overlap\":{overlap},\"icon-ignore-placement\":{overlap},"
            + "\"icon-rotation-alignment\":\"viewport\",\"icon-pitch-alignment\":\"viewport\""
            + (label is null ? "" : "," + TextLayout(label, true))
            + $"}},\"paint\":{{\"icon-opacity\":{Math.Clamp(fade, 0, 1).ToString("R", C)}"
            + (label is null ? "" : "," + TextPaint(label, fade)) + "}}";
    }

    // LabelStyle (docs/DESIGN-DATAVIZ.md 3c, the answers of 2026-12-25): MapLibre's symbol layers reading each feature's t -
    // points at the point (with an IconStyle under, in the icon's own layer: shown or hidden together, IconLayer), lines along
    // the line (symbol-placement line), polygons at the pole of inaccessibility (GL JS's point placement of a polygon). In
    // the machine's own fonts (MapStyleDocument.LocalGlyphs): the font stack is a name only.
    internal static string LabelLayers(string source, GlobeVectorStyle style)
    {
        if (style.Label is not { Attribute.Length: > 0 } label) return "";
        var sb = new StringBuilder();
        void Add(string id, string type, string placement, bool offset)
            => sb.Append($",{{\"id\":\"{id}\",\"type\":\"symbol\",\"source\":\"{source}\",\"filter\":[\"==\",[\"geometry-type\"],\"{type}\"],"
                + $"\"layout\":{{\"symbol-placement\":\"{placement}\",{TextLayout(label, offset)}}},\"paint\":{{{TextPaint(label, style.Fade)}}}}}");
        if (style.Icon is null) Add("label-point", "Point", "point", true);
        Add("label-line", "LineString", "line", false);
        Add("label-polygon", "Polygon", "point", true);
        return sb.ToString();
    }

    // text-offset is in ems (the style spec: "Offset distance of text from its anchor ... in ems"), so Offset's pixels are
    // divided by the size, its y turned; along a line no anchor or offset (GL JS: text-offset across a line is not drawn here)
    static string TextLayout(GlobeLabelStyle label, bool offset)
    {
        string overlap = label.AllowOverlap ? "true" : "false";
        string place = "";
        if (offset)
        {
            double ox = label.Size > 0 ? label.Offset.X / label.Size : 0, oy = label.Size > 0 ? -label.Offset.Y / label.Size : 0;
            place = $",\"text-anchor\":\"{Anchor(label.Anchor)}\",\"text-offset\":[{ox.ToString("R", C)},{oy.ToString("R", C)}]";
        }
        return $"\"text-field\":[\"to-string\",[\"get\",\"t\"]],\"text-font\":[\"{LocalFont}\"],\"text-size\":{label.Size.ToString("R", C)}{place},"
            + $"\"text-allow-overlap\":{overlap},\"text-ignore-placement\":{overlap}";
    }

    static string TextPaint(GlobeLabelStyle label, float fade)
        => $"\"text-color\":\"{Rgba(label.Color)}\",\"text-halo-color\":\"{Rgba(label.HaloColor)}\","
            + $"\"text-halo-width\":{label.HaloWidth.ToString("R", C)},\"text-opacity\":{Math.Clamp(fade, 0, 1).ToString("R", C)}";

    /// <summary>The font stack LabelStyle's layers name: a name only, the glyphs are the machine's own.</summary>
    internal const string LocalFont = "vl-globe local";

    // a JSON string: quotes, backslashes and control characters escaped
    static void JsonString(StringBuilder sb, string text) => sb.Append(System.Text.Json.JsonSerializer.Serialize(text));

    // Offset's pixels in the icon's units at this size, y down; none at size 0 (nothing is drawn)
    static (double X, double Y) IconOffset(GlobeIconStyle icon, float size)
        => size > 0 ? (icon.Offset.X / (double)size, -icon.Offset.Y / (double)size) : (0, 0);

    static string Anchor(VL.Lib.Mathematics.RectangleAnchor a) => a switch
    {
        VL.Lib.Mathematics.RectangleAnchor.TopLeft => "top-left",
        VL.Lib.Mathematics.RectangleAnchor.TopCenter => "top",
        VL.Lib.Mathematics.RectangleAnchor.TopRight => "top-right",
        VL.Lib.Mathematics.RectangleAnchor.MiddleLeft => "left",
        VL.Lib.Mathematics.RectangleAnchor.MiddleRight => "right",
        VL.Lib.Mathematics.RectangleAnchor.BottomLeft => "bottom-left",
        VL.Lib.Mathematics.RectangleAnchor.BottomCenter => "bottom",
        VL.Lib.Mathematics.RectangleAnchor.BottomRight => "bottom-right",
        _ => "center",
    };

    // the draped path's colours (GlobeNode.ToSk): the channels as they are, 0..255
    internal static string Rgba(Color4 c) => string.Format(C, "rgba({0},{1},{2},{3})",
        (int)Math.Clamp(c.R * 255, 0, 255), (int)Math.Clamp(c.G * 255, 0, 255), (int)Math.Clamp(c.B * 255, 0, 255), Math.Clamp(c.A, 0, 1));

    static void Write(StringBuilder sb, Geometry g)
    {
        switch (g)
        {
            case Point p: sb.Append("{\"type\":\"Point\",\"coordinates\":"); Pos(sb, p.Coordinate); sb.Append('}'); break;
            case LineString l: sb.Append("{\"type\":\"LineString\",\"coordinates\":"); Line(sb, l.Coordinates); sb.Append('}'); break;
            case Polygon p: sb.Append("{\"type\":\"Polygon\",\"coordinates\":"); Rings(sb, p); sb.Append('}'); break;
            // the parts of a Multi* or a collection that are empty are left out: an empty Point has no Coordinate
            // (it threw here), an empty ring would be a polygon of nothing (docs/research/SHAPE-COVERAGE.md)
            case MultiPoint mp: sb.Append("{\"type\":\"MultiPoint\",\"coordinates\":"); Line(sb, mp.Coordinates); sb.Append('}'); break;
            case MultiLineString ml:
            {
                sb.Append("{\"type\":\"MultiLineString\",\"coordinates\":[");
                bool first = true;
                for (int i = 0; i < ml.NumGeometries; i++)
                    if (ml.GetGeometryN(i) is { IsEmpty: false } l) { if (!first) sb.Append(','); first = false; Line(sb, l.Coordinates); }
                sb.Append("]}"); break;
            }
            case MultiPolygon mpg:
            {
                sb.Append("{\"type\":\"MultiPolygon\",\"coordinates\":[");
                bool first = true;
                for (int i = 0; i < mpg.NumGeometries; i++)
                    if (mpg.GetGeometryN(i) is Polygon { IsEmpty: false } pg) { if (!first) sb.Append(','); first = false; Rings(sb, pg); }
                sb.Append("]}"); break;
            }
            case GeometryCollection gc:
            {
                sb.Append("{\"type\":\"GeometryCollection\",\"geometries\":[");
                bool first = true;
                for (int i = 0; i < gc.NumGeometries; i++)
                    if (gc.GetGeometryN(i) is { IsEmpty: false } child) { if (!first) sb.Append(','); first = false; Write(sb, child); }
                sb.Append("]}"); break;
            }
        }
    }

    static void Pos(StringBuilder sb, Coordinate c) => sb.Append('[').Append(c.X.ToString("R", C)).Append(',').Append(c.Y.ToString("R", C)).Append(']');

    static void Line(StringBuilder sb, Coordinate[] cs)
    {
        sb.Append('[');
        for (int i = 0; i < cs.Length; i++) { if (i > 0) sb.Append(','); Pos(sb, cs[i]); }
        sb.Append(']');
    }

    static void Rings(StringBuilder sb, Polygon p)
    {
        sb.Append('[');
        Line(sb, p.ExteriorRing.Coordinates);
        foreach (var hole in p.InteriorRings) { sb.Append(','); Line(sb, hole.Coordinates); }
        sb.Append(']');
    }
}
