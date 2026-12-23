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
                sb.Append("\"f\":\"").Append(Rgba(k.Fill)).Append("\",\"l\":\"").Append(Rgba(k.Line))
                  .Append("\",\"w\":").Append(Math.Max(0, k.Width).ToString("R", C))
                  .Append(",\"r\":").Append((style.Marker is not null && k.Size > 0 ? k.Size / 2 : Math.Max(2, k.Width * 2)).ToString("R", C));
                if (k.Height is { } h) { sb.Append(",\"h\":").Append(Math.Max(0, h).ToString("R", C)); extruded = true; }
            }
            sb.Append("},\"geometry\":");
            Write(sb, g);
            sb.Append('}');
        }
        sb.Append("]}}},\"layers\":[");
        if (looks is not null) { Layers(sb, extruded, style.Fade, LineLook(style), LineDashJson(style)); sb.Append(PointLayer("shapes", "", style, true)).Append("]}"); return sb.ToString(); }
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
        var m = style.Marker;
        string paint = m is null
            ? perFeature ? "\"circle-color\":[\"get\",\"l\"],\"circle-radius\":[\"get\",\"r\"]"
                : $"\"circle-color\":\"{Rgba(style.LineColor)}\",\"circle-radius\":{Math.Max(2, style.LineWidth * 2).ToString(C)}"
            : (perFeature
                ? "\"circle-color\":[\"get\",\"f\"],\"circle-radius\":[\"get\",\"r\"],\"circle-stroke-color\":[\"get\",\"l\"],\"circle-stroke-width\":[\"get\",\"w\"]"
                : $"\"circle-color\":\"{Rgba(m.FillColor)}\",\"circle-radius\":{(m.Size / 2).ToString("R", C)},\"circle-stroke-color\":\"{Rgba(m.OutlineColor)}\",\"circle-stroke-width\":{m.OutlineWidth.ToString("R", C)}")
              + ",\"circle-pitch-scale\":\"viewport\"";
        string meta = m is null ? "" : $",\"metadata\":{{\"vl-globe:marker\":\"{m.Shape.ToString().ToLowerInvariant()}\",\"vl-globe:rotation\":{m.Rotation.ToString("R", C)}}}";
        string layer = sourceLayer.Length == 0 ? "" : $",\"source-layer\":\"{sourceLayer}\"";
        return $"{{\"id\":\"point\",\"type\":\"circle\",\"source\":\"{source}\"{layer},\"filter\":[\"==\",[\"geometry-type\"],\"Point\"],\"paint\":{{{paint}}}{meta}}}";
    }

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
