using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;

namespace VL.Globe;

// The /// text is the tooltip; the reasoning is here.
//
// Vector layers on the globe (ROADMAP 0.1 item 4). Draped into the tiles' images by SkiaSharp at first
// (item 3, 2026-11-21, "问题不大"); since 2026-11-24 every FeatureLayer, Geometry and Graticule is a GPU
// layer of its own, as MapLibre's GeoJSON layers, with or without VectorTiles - the user: "有vectorTiles和
// 没有都应该统一的画法 ... 肯定是要作为独立的layer存在" (GlobeNode.ShapesOnTheGpu, Styling/GeometryStyle).
//
// Shaped as VL.Mapsui's FeatureLayer / Geometry / VectorStyle, so a patch moves between the 2D map and
// the globe by changing the category: Features + Style + Name + Enabled in, a layer out.
//
// One Input, layers composed upstream (docs/DESIGN-NODES.md, the user's decision 2026-11-23): as VL.Skia's
// Renderer takes one layer and Group composes them ("leftmost is drawn first"), Globe and GlobeWindow take
// one GlobeLayer and Group / Group (Spectral) here compose them. Every surface thing is a layer -
// OpenStreetMap and XyzTiles too (TileSources.cs) - as in Mapsui, MapLibre, OpenLayers and deck.gl, the
// basemap being the bottom one.

/// <summary>How shapes are drawn: the output of VectorStyle, MarkerStyle and the nodes that vary a style by attribute.</summary>
// One public type for every style node and every Style pin (docs/DESIGN-DATAVIZ.md, the user 2026-12-23), as VL.Mapsui's
// IStyle. Inside, a layer draws one form: a VectorStyle whose points may be markers (Resolve).
public abstract record GlobeStyle
{
    // a MarkerStyle alone styles the points; lines and polygons in VectorStyle's defaults (the user, 2026-12-23)
    internal static GlobeVectorStyle Resolve(GlobeStyle? style) => style switch
    {
        GlobeVectorStyle v => v,
        GlobeMarkerStyle m => GlobeVectorStyle.Default with { Marker = m },
        GlobeIconStyle i => GlobeVectorStyle.Default with { Icon = i },
        GlobeLabelStyle l => Resolve(l.Style) with { Label = l },
        GlobeGeometryStyle g => GlobeVectorStyle.Default with
        {
            ByGeometry = new GeometryStyles(g.Point is null ? null : Resolve(g.Point), g.Line is null ? null : Resolve(g.Line),
                g.Polygon is null ? null : Resolve(g.Polygon)),
        },
        _ => GlobeVectorStyle.Default,
    };
}

/// <summary>A style for each kind of geometry: points, lines, polygons.</summary>
// docs/DESIGN-DATAVIZ.md 3c and the answers of 2026-12-25: VL.Mapsui's StyleByGeometry (its ThemeStyle), MapLibre's way of
// drawing mixed data - a fill, a line and a circle or symbol layer each filtered by geometry type. A pin left unwired draws
// nothing of its kind, said in Error Message; a polygon's outline is its Polygon style's line; polygons drawn under lines,
// lines under points; any style in any pin.
public sealed record GlobeGeometryStyle(GlobeStyle? Point, GlobeStyle? Line, GlobeStyle? Polygon) : GlobeStyle
{
    // hand-written: properties of the base type, as the family's rule for records asks
    public override string ToString() => "StyleByGeometry";
}

/// <summary>StyleByGeometry's styles, resolved; null for a pin left unwired.</summary>
internal sealed record GeometryStyles(GlobeVectorStyle? Point, GlobeVectorStyle? Line, GlobeVectorStyle? Polygon)
{
    /// <summary>The style for a geometry's kind; null when that pin is unwired, or for a collection (drawn part by part).</summary>
    internal GlobeVectorStyle? For(Geometry? g) => Kind(g) switch { "point" => Point, "line" => Line, "polygon" => Polygon, _ => null };

    internal static string? Kind(Geometry? g) => g switch
    {
        IPuntal => "point",
        ILineal => "line",
        IPolygonal => "polygon",
        _ => null,
    };

    internal IEnumerable<GlobeVectorStyle> All => new[] { Point, Line, Polygon }.Where(s => s is not null)!;

    internal GeometryStyles Map(Func<GlobeVectorStyle, GlobeVectorStyle> f)
        => new(Point is null ? null : f(Point), Line is null ? null : f(Line), Polygon is null ? null : f(Polygon));
}

/// <summary>Text from an attribute drawn over the shapes of another style: at points, along lines, inside polygons.</summary>
// docs/DESIGN-DATAVIZ.md 3c and the answers of 2026-12-25: MapLibre's symbol layers with text-field, in the machine's own fonts
// (nothing fetched, CJK through the system's fallback); points at the point, lines along the line, polygons at their pole of
// inaccessibility (GL JS's placement for each); Anchor as IconStyle's; with an IconStyle under, icon and text in one symbol
// layer, shown or hidden together. A halo by default (MapLibre has none) so labels read on any map.
public sealed record GlobeLabelStyle(GlobeStyle? Style, string Attribute, float Size, Color4 Color, Color4 HaloColor, float HaloWidth,
    VL.Lib.Mathematics.RectangleAnchor Anchor, Vector2 Offset, bool AllowOverlap) : GlobeStyle
{
    // hand-written: a property of the base type (the style under), as the family's rule for records asks
    public override string ToString() => $"LabelStyle '{Attribute}' {Size}";
}

/// <summary>How points are drawn: a picture at its own pixel size times Size, facing the screen.</summary>
// docs/DESIGN-DATAVIZ.md 3c and the answers of 2026-12-25: MapLibre's symbol layer with icon-image, drawn by the engine's
// symbol path (the basemap's icons: screen-facing, collision with every layer's labels, the top layer placed first).
// Anchor is VL's RectangleAnchor (as VL.Skia's DrawImage); Offset in pixels with y up, as every other y in this library
// (MapLibre's icon-offset has y down); no image draws nothing and is said on the layer; no tint (MapLibre tints SDF icons only).
public sealed record GlobeIconStyle(SKImage? Image, float Size, float Rotation, VL.Lib.Mathematics.RectangleAnchor Anchor, Vector2 Offset, bool AllowOverlap) : GlobeStyle
{
    // the picture compared by reference, as VL hands the same SKImage on while the file holds
    public override string ToString() => Image is null ? "IconStyle (no image)" : $"IconStyle {Image.Width}x{Image.Height} x{Size}";
}

/// <summary>The shape of a marker.</summary>
public enum MarkerShape { Circle, Square, Triangle, Diamond, Cross, X, Star }

/// <summary>How points are drawn: a shape of a size in pixels, facing the screen.</summary>
// Drawn by the GPU's circle path with the shape's distance function in the shader (GlobeCircle.sdsl), no image
// (docs/DESIGN-DATAVIZ.md 3c). Pixels only, facing the screen: the user, 2026-12-23, "如果是marker的话，其实大小不应该依照
// 地面吧，应该是屏幕像素尺寸" - a size on the ground is a buffered polygon.
public sealed record GlobeMarkerStyle(MarkerShape Shape, float Size, Color4 FillColor, Color4 OutlineColor, float OutlineWidth, float Rotation) : GlobeStyle
{
    public override string ToString() => $"MarkerStyle {Shape} {Size}";
}

/// <summary>How a vector layer is drawn: fill, line colour and width in pixels, the line's dashes, ends and corners.</summary>
public sealed record GlobeVectorStyle(Color4 FillColor, Color4 LineColor, float LineWidth) : GlobeStyle
{
    internal static readonly GlobeVectorStyle Default = new(new Color4(1, 0, 0, 0.3f), new Color4(1, 0, 0, 1), 2f);

    // Line Dash, Line Cap, Line Join (docs/DESIGN-DATAVIZ.md 3c, the user 2026-12-23): MapLibre's line-dasharray (in line
    // widths), line-cap and line-join, with VL.Mapsui's defaults - Butt ends, Round corners (MapLibre's join is Miter). The
    // enums are SkiaSharp's, as VL.Mapsui's VectorStyle and vvvv's Skia Stroke take them.
    /// <summary>Dash and gap lengths in line widths; empty for a solid line.</summary>
    internal IReadOnlyList<float> LineDash { get; init; } = Array.Empty<float>();
    internal SKStrokeCap LineCap { get; init; } = SKStrokeCap.Butt;
    internal SKStrokeJoin LineJoin { get; init; } = SKStrokeJoin.Round;
    /// <summary>The points drawn as this marker; null: as small circles in the line colour.</summary>
    internal GlobeMarkerStyle? Marker { get; init; }
    /// <summary>The points drawn as this picture; null: as Marker or small circles.</summary>
    internal GlobeIconStyle? Icon { get; init; }
    /// <summary>Text drawn over the shapes, from each feature's attribute; null: none.</summary>
    internal GlobeLabelStyle? Label { get; init; }
    /// <summary>StyleByGeometry's style for each kind of geometry; null: every kind in this style.</summary>
    internal GeometryStyles? ByGeometry { get; init; }
    /// <summary>A style node's own word for Error Message: what it could not do with what was wired.</summary>
    internal string Note { get; init; } = "";

    // Data-driven looks (docs/DESIGN-GIS-1.md section 5): StyleByValue and StyleByCategory give each feature its own
    // look, Extrusion a height. The style nodes are process nodes that hand out the same instance while their inputs
    // hold, so these delegates keep their identity (the layer rebuilds on a change of its looks, not of the delegate).
    // FeatureLayer computes the looks on the CPU and writes them into each feature's GeoJSON properties; the GPU's
    // style reads them back with ["get", ...] - deck.gl's accessors, on the one draw path every vector layer takes.
    /// <summary>Each feature's look; null when the feature has none (not drawn). Unset: every feature in the colours above.</summary>
    internal Func<IFeature, FeatureLook?>? ByFeature { get; init; }
    /// <summary>Each polygon's height in metres; null when the feature has none (not drawn). Unset: flat.</summary>
    internal Func<IFeature, double?>? Height { get; init; }
    /// <summary>Why a feature has no look, for Error Message: "no number in 'pop'".</summary>
    internal string Needs { get; init; } = "";
    /// <summary>The layer's Opacity, applied to the looks ByFeature gives (FillColor and LineColor carry it already).</summary>
    internal float Fade { get; init; } = 1;

    /// <summary>Drawn with a look per feature (FeatureLayer's Looks): it reads attributes, or picks a style by geometry.</summary>
    internal bool IsDataDriven => ReadsAttributes || ByGeometry is not null;

    /// <summary>Reads the features' attributes: a Geometry layer, which has none, cannot draw it as meant.</summary>
    internal bool ReadsAttributes => ByFeature is not null || Height is not null || Label is not null
        || ByGeometry is { } bg && bg.All.Any(s => s.ReadsAttributes);

    /// <summary>Why <paramref name="feature"/> has no look, for Error Message.</summary>
    internal string WhyNot(IFeature feature)
    {
        if (ByGeometry is { } bg && GeometryStyles.Kind(feature.Geometry) is { } kind)
            return bg.For(feature.Geometry) is { } sub ? sub.WhyNot(feature) : $"StyleByGeometry has no {char.ToUpperInvariant(kind[0])}{kind[1..]} style";
        return Needs;
    }

    /// <summary>What keeps the style from drawing, for Error Message; empty when nothing.</summary>
    internal string Problem => string.Join("; ", new[]
    {
        Icon is { Image: null } ? "IconStyle: no image" : "",
        Label is { Attribute.Length: 0 } ? "LabelStyle: no attribute" : "",
        Note,
    }.Concat(ByGeometry?.All.Select(s => s.Problem) ?? Enumerable.Empty<string>()).Where(m => m.Length > 0).Distinct());

    /// <summary>The look of <paramref name="feature"/>, or null when it is not drawn.</summary>
    internal FeatureLook? LookOf(IFeature feature)
    {
        FeatureLook look;
        if (ByFeature is { } by)
        {
            if (by(feature) is not { } l) return null;
            look = l with { Fill = Faded(l.Fill, Fade), Line = Faded(l.Line, Fade) };
        }
        else if (ByGeometry is { } bg)
        {
            // the style of the feature's kind, faded with the layer already (GlobeLayer.Faded); an unwired kind is not drawn
            if (bg.For(feature.Geometry)?.LookOf(feature) is not { } l) return null;
            look = l;
        }
        else look = PlainLook(feature.Geometry);
        if (Height is { } height)
        {
            if (height(feature) is not { } metres) return null;
            look = look with { Height = metres };
        }
        // a feature without the attribute is drawn without a label
        if (Label is { } label) look = look with { Text = StyleValues.Text(feature, label.Attribute) };
        return look;
    }

    static Color4 Faded(Color4 c, float o) => new(c.R, c.G, c.B, c.A * o);

    // a point's look is the marker's when there is one: fill, outline colour, outline width, size
    // ... or the icon's size (a factor of the picture's pixels)
    internal FeatureLook PlainLook(Geometry? geometry)
        => Icon is { } i && geometry is IPuntal ? new FeatureLook(FillColor, LineColor, LineWidth, Size: i.Size)
            : Marker is { } m && geometry is IPuntal
            ? new FeatureLook(m.FillColor, m.OutlineColor, m.OutlineWidth, Size: m.Size)
            : new FeatureLook(FillColor, LineColor, LineWidth);

    // a hand-written ToString: the generated one would print the delegates
    public override string ToString() => IsDataDriven ? "VectorStyle (by feature)" : $"VectorStyle {FillColor} {LineColor} {LineWidth}";

    // Equality by content, the dashes too: a layer's Signature hashes its style, and VectorStyle - a static node - makes a
    // new record with a new array every frame; compared by reference, the layer was rebuilt every frame. The delegates
    // stay compared by reference (the style nodes hand out the same instance while their inputs hold).
    public bool Equals(GlobeVectorStyle? other) => other is not null && FillColor == other.FillColor && LineColor == other.LineColor
        && LineWidth == other.LineWidth && LineCap == other.LineCap && LineJoin == other.LineJoin
        && LineDash.SequenceEqual(other.LineDash) && Equals(Marker, other.Marker) && Equals(Icon, other.Icon) && Equals(Label, other.Label) && Equals(ByGeometry, other.ByGeometry) && Note == other.Note && ReferenceEquals(ByFeature, other.ByFeature) && ReferenceEquals(Height, other.Height)
        && Needs == other.Needs && Fade == other.Fade;

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(FillColor); h.Add(LineColor); h.Add(LineWidth); h.Add(LineCap); h.Add(LineJoin);
        foreach (var d in LineDash) h.Add(d);
        h.Add(Marker); h.Add(Icon); h.Add(Label); h.Add(ByGeometry); h.Add(Note); h.Add(ByFeature); h.Add(Height); h.Add(Needs); h.Add(Fade);
        return h.ToHashCode();
    }
}

/// <summary>One feature's look: its fill and line colour, line width in pixels, for an extruded polygon its height in metres, for a marker its size in pixels.</summary>
internal readonly record struct FeatureLook(Color4 Fill, Color4 Line, float Width, double? Height = null, float Size = 0, string? Text = null);

/// <summary>Something drawn on the globe's surface: tiles, features or vector tiles, or a group of them. For Globe's or GlobeWindow's Input.</summary>
public sealed class GlobeLayer
{
    // raster tiles (OpenStreetMap, XyzTiles): the globe's tiles come from here
    internal GlobeTileSource? Raster;
    // a group (Group, Group (Spectral)): its layers in order, first at the bottom
    internal IReadOnlyList<GlobeLayer>? Children;
    // a tile layer's opacity: over the layers under it, or for the bottom one over the globe's Background
    internal float Opacity = 1;

    /// <summary>The layers to draw, groups opened, in order (first at the bottom); disabled ones and their groups' contents left out.</summary>
    internal IEnumerable<GlobeLayer> Leaves()
    {
        if (!Enabled) yield break;
        if (Children is null) { yield return this; yield break; }
        foreach (var c in Children)
            if (c is not null)
                foreach (var l in c.Leaves()) yield return l;
    }

    internal IReadOnlyList<Geometry> Geometries = Array.Empty<Geometry>();
    // FeatureLayer's features, one for each of Geometries (Pick hands them back); null for Geometry
    internal IReadOnlyList<IFeature>? Features;
    // a data-driven style's look of each of Geometries (GlobeVectorStyle.LookOf); null when the style is plain
    internal IReadOnlyList<FeatureLook>? Looks;
    internal GlobeVectorStyle Style = GlobeVectorStyle.Default;
    internal bool Enabled = true;
    internal string Name = "";
    // FeatureLayer's and Geometry's credit for the user's own data (tile layers carry their source's)
    internal string Attribution = "";
    // a VectorTiles layer: a MapLibre style, drawn by the GPU (Engine/Gpu/GpuVectorTiles)
    internal Engine.VectorTiles.VectorTileService? Vector;
    // a FeatureLayer's or Geometry's GPU layer before its content changed: drawn until Vector's tiles are all built
    internal Engine.VectorTiles.VectorTileService? PreviousVector;
    // a Hillshade layer (docs/DESIGN-HILLSHADE.md): its look, and the terrain whose heights it shades
    internal Engine.Gpu.HillshadePaint? Hillshade;
    internal GlobeTerrain? Shade;
    // where the layer goes: Top, over everything under it in the Input; Middle, inside the nearest VectorTiles style
    // under it, over its land, under its roads, buildings and labels (Mapbox's slot; docs/DESIGN-HILLSHADE.md section 8)
    internal LayerSlot Slot = LayerSlot.Top;

    /// <summary>True when the layer has something to drape.</summary>
    internal bool HasContent => Raster is not null || Vector is { Document: not null } || Geometries.Count > 0 || IsShading;

    /// <summary>A hillshade with a terrain switched on.</summary>
    internal bool IsShading => Hillshade is not null && Shade is { Enabled: true };

    // Content, not identity: FromWKT and the collection nodes build new objects every frame, and the
    // tiles redraw their overlays only when this changes.
    internal long Signature()
    {
        var h = new HashCode();
        h.Add(Enabled);
        if (Raster is { } r) { h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(r)); h.Add(Opacity); }
        if (Vector is { } v) { h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v)); h.Add(v.Version); }
        h.Add(Style);
        h.Add(Geometries.Count);
        foreach (var g in Geometries)
            foreach (var c in g.Coordinates) { h.Add(c.X); h.Add(c.Y); }
        if (Looks is { } looks) foreach (var l in looks) h.Add(l);
        return h.ToHashCode();
    }

    internal void Set(IEnumerable<Geometry?>? geometries, GlobeStyle? style, bool enabled, string? name, float opacity = 1f)
    {
        Geometries = geometries?.Where(g => g is { IsEmpty: false }).Select(g => g!).ToList() ?? new List<Geometry>();
        Style = Faded(GlobeStyle.Resolve(style), opacity);
        Enabled = enabled;
        Name = name ?? "";
        Looks = null;
    }

    // a shape layer's Opacity: its fill's and line's alpha times it (the style's own alpha kept underneath)
    internal static GlobeVectorStyle Faded(GlobeVectorStyle style, float opacity)
    {
        float o = Math.Clamp(opacity, 0f, 1f);
        if (o >= 1f) return style;
        return style with
        {
            FillColor = new Color4(style.FillColor.R, style.FillColor.G, style.FillColor.B, style.FillColor.A * o),
            LineColor = new Color4(style.LineColor.R, style.LineColor.G, style.LineColor.B, style.LineColor.A * o),
            Marker = style.Marker is { } m ? m with
            {
                FillColor = new Color4(m.FillColor.R, m.FillColor.G, m.FillColor.B, m.FillColor.A * o),
                OutlineColor = new Color4(m.OutlineColor.R, m.OutlineColor.G, m.OutlineColor.B, m.OutlineColor.A * o),
            } : null,
            Fade = style.Fade * o,
            ByGeometry = style.ByGeometry?.Map(s => Faded(s, o)),
        };
    }

    // StyleByGeometry draws a GeometryCollection part by part, each in its kind's style (the answers of 2026-12-25), as
    // geojson-vt turns a collection into a feature per part: each part paired with its feature (Pick hands back the feature)
    internal static IEnumerable<(IFeature Feature, Geometry Part)> Parts(IFeature feature, Geometry geometry)
    {
        if (geometry is GeometryCollection gc && GeometryStyles.Kind(gc) is null)
        {
            for (int i = 0; i < gc.NumGeometries; i++)
                foreach (var p in Parts(feature, gc.GetGeometryN(i))) yield return p;
        }
        else if (!geometry.IsEmpty) yield return (feature, geometry);
    }

    // each kept feature's look (a data-driven style); features without one not drawn, and why counted
    internal static (List<IFeature> Features, List<Geometry> Geometries, List<FeatureLook> Looks, string Message) LooksOf(
        IReadOnlyList<IFeature> features, IReadOnlyList<Geometry> geometries, GlobeVectorStyle faded, int total)
    {
        var looks = new List<FeatureLook>(features.Count);
        var drawn = new List<IFeature>(features.Count);
        var drawnGeometries = new List<Geometry>(features.Count);
        var why = new Dictionary<string, int>();
        for (int i = 0; i < features.Count; i++)
        {
            foreach (var (f, part) in faded.ByGeometry is null ? new[] { (features[i], geometries[i]) } : Parts(features[i], geometries[i]))
            {
                // a part is looked at as a feature of its own, with the feature's attributes
                var asDrawn = ReferenceEquals(part, f.Geometry) ? f : new NetTopologySuite.Features.Feature(part, f.Attributes);
                if (faded.LookOf(asDrawn) is { } look) { looks.Add(look); drawn.Add(f); drawnGeometries.Add(part); }
                else { var w = faded.WhyNot(asDrawn); why[w] = why.GetValueOrDefault(w) + 1; }
            }
        }
        var message = string.Join("; ", why.Select(kv => NotDrawn(kv.Value, total, kv.Key)));
        return (drawn, drawnGeometries, looks, message);
    }

    // "2 of 5 not drawn: empty" - VL.Mapsui's shape of a partial failure (Outcome.NotDrawn there)
    internal static string NotDrawn(int some, int all, string why)
        => some == 0 ? "" : some == all && all == 1 ? $"not drawn: {why}" : $"{some} of {all} not drawn: {why}";

    // The latitude Web Mercator ends at; vector shapes stop there (docs/DESIGN-DATAVIZ.md 3c: filling to the pole later).
    internal const double MaxLatitude = 85.0511287798066;

    // What a shape layer can draw of one geometry (docs/DESIGN-DATAVIZ.md 3b, the user 2026-12-23: what cannot be drawn
    // is said, never fixed in silence). The SRID as VL.Mapsui reads it (GeometryLayerNode): 0 and 4326 are longitude and
    // latitude, 3857 is converted here, any other is refused - Reproject belongs to VL.PROJ, not to a layer. An invalid
    // geometry (NTS IsValid: a self-crossing ring) is drawn as it is and counted (the user, 2026-12-23, after Natural
    // Earth's own USA and Sudan were dropped: MapLibre and QGIS draw such data too; MakeValid is the user's to wire). A
    // shape reaching past MaxLatitude is drawn up to it and counted, so the cut is said.
    // Said where (the user, 2026-12-25): what is drawn anyway (invalid, past the limit) goes to the log, once per content -
    // on the node it read as an error in every patch of Natural Earth's countries; what is not drawn stays the node's
    // warning and makes Success false.
    internal static Geometry? Drawable(Geometry? g, out string reason, out bool polar) => Drawable(g, out reason, out polar, out _);

    internal static Geometry? Drawable(Geometry? g, out string reason, out bool polar, out bool invalid)
    {
        reason = ""; polar = false; invalid = false;
        if (g is null || g.IsEmpty) { reason = "empty"; return null; }
        // 0 and NTS's own default -1 (a GeometryFactory or WKTReader made without one) say "unknown": taken as lon/lat
        switch (g.SRID)
        {
            case <= 0: case 4326: break;
            case 3857: g = WebMercator.ToLonLat(g); break;
            default: reason = $"EPSG:{g.SRID} not supported"; return null;
        }
        // a NaN or infinite coordinate cannot be placed at all: not drawn
        if (!CoordinatesFinite(g)) { reason = "coordinates not numbers"; return null; }
        invalid = !g.IsValid;
        var e = g.EnvelopeInternal;
        polar = e.MaxY > MaxLatitude || e.MinY < -MaxLatitude;
        return g;
    }

    static bool CoordinatesFinite(Geometry g)
    {
        foreach (var c in g.Coordinates) if (!double.IsFinite(c.X) || !double.IsFinite(c.Y)) return false;
        return true;
    }

    // Prepare once per content, not per frame: Update runs every frame and IsValid is n log n, while upstream static nodes
    // (FromWKT) hand new equal objects each frame. Compared as VL.NetTopologySuite's SpatialIndex does: the same object
    // first, then SRID and EqualsExact (Z is not drawn, so not compared).
    List<Geometry?>? _preparedFrom;
    (List<Geometry> Drawn, List<int> Index, string Message, string Note) _prepared;

    internal (List<Geometry> Drawn, List<int> Index, string Message, string Note) PrepareOnce(List<Geometry?> all)
    {
        if (_preparedFrom is { } last && last.Count == all.Count)
        {
            bool same = true;
            for (int i = 0; i < all.Count && same; i++)
                same = ReferenceEquals(last[i], all[i])
                    || (last[i] is { } a && all[i] is { } b && a.SRID == b.SRID && a.EqualsExact(b));
            if (same) return _prepared;
        }
        _preparedFrom = all;
        return _prepared = Prepare(all);
    }

    // The geometries a layer draws (converted where needed), its Error Message (what is not drawn: one clause per reason,
    // in order) and a note for the log (what is drawn but may look wrong).
    internal static (List<Geometry> Drawn, List<int> Index, string Message, string Note) Prepare(IReadOnlyList<Geometry?> all)
    {
        var drawn = new List<Geometry>(all.Count);
        var index = new List<int>(all.Count);
        var reasons = new List<(string Why, int Count)>();
        int polar = 0, invalid = 0;
        for (int i = 0; i < all.Count; i++)
        {
            if (Drawable(all[i], out var why, out bool p, out bool bad) is { } g) { drawn.Add(g); index.Add(i); if (p) polar++; if (bad) invalid++; continue; }
            int k = reasons.FindIndex(r => r.Why == why);
            if (k < 0) reasons.Add((why, 1)); else reasons[k] = (why, reasons[k].Count + 1);
        }
        var clauses = reasons.Select(r => NotDrawn(r.Count, all.Count, r.Why)).ToList();
        var notes = new List<string>();
        if (invalid > 0)
            notes.Add((invalid == 1 && all.Count == 1 ? "" : $"{invalid} of {all.Count} ") + "invalid: drawn as they are, may look wrong");
        if (polar > 0)
            notes.Add((polar == 1 && all.Count == 1 ? "" : $"{polar} of {all.Count} ")
                + $"beyond {MaxLatitude:0.##} degrees latitude: drawn up to it");
        return (drawn, index, string.Join("; ", clauses), string.Join("; ", notes));
    }
}

// EPSG:3857 metres to longitude and latitude in degrees (EPSG:4326), on a copy.
internal static class WebMercator
{
    const double R = 6378137.0;

    internal static Geometry ToLonLat(Geometry g)
    {
        var copy = g.Copy();
        copy.Apply(new MetresToDegrees());
        copy.SRID = 4326;
        return copy;
    }

    sealed class MetresToDegrees : ICoordinateSequenceFilter
    {
        public void Filter(CoordinateSequence seq, int i)
        {
            double x = seq.GetX(i), y = seq.GetY(i);
            seq.SetX(i, x / R * 180 / Math.PI);
            seq.SetY(i, Math.Atan(Math.Sinh(y / R)) * 180 / Math.PI);
        }
        public bool Done => false;
        public bool GeometryChanged => true;
    }
}

/// <summary>A grid of meridians and parallels on the globe.</summary>
[ProcessNode(Name = "Graticule", Category = "Globe.Layers")]
public sealed class GlobeGraticuleNode
{
    readonly GlobeLayer _layer = new() { Name = "Graticule" };
    double _spacing = double.NaN;

    /// <param name="spacing">Degrees between the lines.</param>
    /// <param name="lineColor">Unconnected gives a translucent white.</param>
    /// <param name="lineWidth">Pixels.</param>
    /// <param name="opacity">0 to 1.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="enabled">Hides the grid while off.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(double spacing = 10, Color4? lineColor = null, float lineWidth = 1f, float opacity = 1f, string name = "Graticule", bool enabled = true)
    {
        // VL.Mapsui's Graticule, a layer of lines drawn by the GPU; built again only when the spacing changes
        if (spacing != _spacing)
        {
            _spacing = spacing;
            _layer.Geometries = Engine.Camera.Picking.Graticule(spacing);
        }
        _layer.Style = GlobeLayer.Faded(new GlobeVectorStyle(new Color4(0, 0, 0, 0), lineColor ?? new Color4(1, 1, 1, 0.5f), Math.Max(0, lineWidth)), opacity);
        _layer.Enabled = enabled;
        _layer.Name = name ?? "";
        return _layer;
    }
}

/// <summary>Layers drawn as one, leftmost at the bottom.</summary>
/// <remarks>Ctrl+ and Ctrl- add and remove inputs, as Skia's and Stride's Group.</remarks>
[ProcessNode(Name = "Group", Category = "Globe.Layers")]
public sealed class GlobeGroupNode
{
    readonly GlobeLayer _layer = new() { Name = "Group" };

    /// <param name="input">The layers, leftmost at the bottom.</param>
    /// <param name="enabled">Hides all of them while off.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update([Pin(PinGroupKind = VL.Model.PinGroupKind.Collection, PinGroupDefaultCount = 2)] VL.Lib.Collections.Spread<GlobeLayer> input, bool enabled = true)
    {
        _layer.Children = input?.ToArray() ?? Array.Empty<GlobeLayer>();
        _layer.Enabled = enabled;
        return _layer;
    }
}

/// <summary>A spread of layers drawn as one, the first at the bottom.</summary>
[ProcessNode(Name = "Group (Spectral)", Category = "Globe.Layers")]
public sealed class GlobeGroupSpectralNode
{
    readonly GlobeLayer _layer = new() { Name = "Group" };

    /// <param name="input">The layers, the first at the bottom.</param>
    /// <param name="enabled">Hides all of them while off.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(IEnumerable<GlobeLayer>? input = null, bool enabled = true)
    {
        _layer.Children = input?.ToArray() ?? Array.Empty<GlobeLayer>();
        _layer.Enabled = enabled;
        return _layer;
    }
}

/// <summary>How a vector layer is drawn on the globe.</summary>
[Name("Styles")]   // namespace VL.Globe + Styles = category Globe.Styles
public static partial class GlobeStyleNodes
{
    /// <summary>Fill, line colour, width, dashes, ends and corners for FeatureLayer and Geometry.</summary>
    /// <param name="fillColor">The polygon fill. Unconnected gives a translucent red.</param>
    /// <param name="lineColor">Lines and polygon outlines. Unconnected gives red.</param>
    /// <param name="lineWidth">Line width in pixels.</param>
    /// <param name="lineDash">Dash and gap lengths, in line widths. Empty draws a solid line.</param>
    /// <param name="lineCap">How a line's ends are drawn, and its dashes' ends.</param>
    /// <param name="lineJoin">How a line's corners are drawn.</param>
    [return: Pin(Name = "Output")]
    public static GlobeStyle VectorStyle(Color4? fillColor = null, Color4? lineColor = null, float lineWidth = 2f,
        IEnumerable<float>? lineDash = null, SKStrokeCap lineCap = SKStrokeCap.Butt, SKStrokeJoin lineJoin = SKStrokeJoin.Round)
        => new GlobeVectorStyle(fillColor ?? GlobeVectorStyle.Default.FillColor, lineColor ?? GlobeVectorStyle.Default.LineColor, Math.Max(0, lineWidth))
        {
            LineDash = Dashes(lineDash), LineCap = lineCap, LineJoin = lineJoin,
        };

    // docs/DESIGN-DATAVIZ.md 3c: ArcGIS's SimpleMarkerSymbol, QGIS's simple marker and Leaflet's marker name it; the shapes
    // are QGIS's commonest seven. Fill red as VectorStyle's points; the outline outside the shape, as MapLibre's circle-stroke.
    /// <summary>Points drawn as a shape - circle, square, triangle, diamond, cross, X or star - of a size in pixels.</summary>
    /// <remarks>For FeatureLayer and Geometry. The shape faces the screen and keeps its size at any height. Lines and polygons are drawn in VectorStyle's defaults.</remarks>
    /// <param name="shape">The shape.</param>
    /// <param name="size">Its width in pixels.</param>
    /// <param name="fillColor">Its fill. Unconnected gives red.</param>
    /// <param name="outlineColor">Its outline. Unconnected gives white.</param>
    /// <param name="outlineWidth">The outline's width in pixels, around the shape; 0 draws none.</param>
    /// <param name="rotation">Clockwise from the screen's up, in cycles: 0.25 is a quarter turn.</param>
    [return: Pin(Name = "Output")]
    public static GlobeStyle MarkerStyle(MarkerShape shape = MarkerShape.Circle, float size = 10f, Color4? fillColor = null, Color4? outlineColor = null,
        float outlineWidth = 0f, float rotation = 0f)
        => new GlobeMarkerStyle(Enum.IsDefined(shape) ? shape : MarkerShape.Circle, float.IsFinite(size) ? Math.Max(0, size) : 0,
            fillColor ?? new Color4(1, 0, 0, 1), outlineColor ?? new Color4(1, 1, 1, 1),
            float.IsFinite(outlineWidth) ? Math.Max(0, outlineWidth) : 0, float.IsFinite(rotation) ? rotation : 0);

    // docs/DESIGN-DATAVIZ.md 3c: MapLibre's icon-image, icon-size, icon-rotate, icon-anchor, icon-offset, icon-allow-overlap;
    // VL.Mapsui's SymbolStyle (Image). The picture an SKImage from vvvv's ImageReader (a Path only on a reader node).
    /// <summary>Points drawn as a picture, at its own size in pixels times Size, facing the screen.</summary>
    /// <remarks>For FeatureLayer and Geometry. Read the picture with ImageReader. An icon that would cover another label or icon is hidden unless Allow Overlap is on; the layer drawn on top keeps its own. Lines and polygons are drawn in VectorStyle's defaults.</remarks>
    /// <param name="image">The picture. Unconnected draws no points.</param>
    /// <param name="size">A factor of the picture's pixels: 1 is its own size, 0.5 half.</param>
    /// <param name="rotation">Clockwise from the screen's up, in cycles: 0.25 is a quarter turn.</param>
    /// <param name="anchor">The point of the picture that sits on the point.</param>
    /// <param name="offset">Moves the picture by pixels on the screen, y up.</param>
    /// <param name="allowOverlap">Shows every icon, even where it covers another label or icon.</param>
    [return: Pin(Name = "Output")]
    public static GlobeStyle IconStyle(SKImage? image = null, float size = 1f, float rotation = 0f,
        VL.Lib.Mathematics.RectangleAnchor anchor = VL.Lib.Mathematics.RectangleAnchor.Center, Vector2 offset = default, bool allowOverlap = false)
        => new GlobeIconStyle(image, float.IsFinite(size) ? Math.Max(0, size) : 0, float.IsFinite(rotation) ? rotation : 0,
            Enum.IsDefined(anchor) ? anchor : VL.Lib.Mathematics.RectangleAnchor.Center,
            float.IsFinite(offset.X) && float.IsFinite(offset.Y) ? offset : Vector2.Zero, allowOverlap);

    // docs/DESIGN-DATAVIZ.md 3c: MapLibre's text-field, text-size, text-color, text-halo-color, text-halo-width, text-anchor,
    // text-offset, text-allow-overlap; VL.Mapsui's LabelStyle. A halo by default, white at 0.9: labels read on any map.
    /// <summary>Text from an attribute over the shapes of Style: at points, along lines, inside polygons.</summary>
    /// <remarks>For FeatureLayer. Drawn in the system's own fonts, Chinese and Japanese too; nothing is fetched. A label that would cover another label or icon is hidden unless Allow Overlap is on; with an IconStyle under, the icon and its label show together.</remarks>
    /// <param name="style">How the shapes under the labels are drawn. Unconnected gives VectorStyle's defaults.</param>
    /// <param name="attribute">The attribute whose value is the text. A feature without it has no label.</param>
    /// <param name="size">The text's height in pixels.</param>
    /// <param name="color">The text's colour. Unconnected gives black.</param>
    /// <param name="haloColor">The outline round the letters. Unconnected gives white.</param>
    /// <param name="haloWidth">The outline's width in pixels; 0 draws none.</param>
    /// <param name="anchor">The point of the text that sits on the feature's point: TopCenter puts the text below it.</param>
    /// <param name="offset">Moves the text by pixels on the screen, y up. Not along lines.</param>
    /// <param name="allowOverlap">Shows every label, even where it covers another label or icon.</param>
    [return: Pin(Name = "Output")]
    public static GlobeStyle LabelStyle(GlobeStyle? style = null, string attribute = "", float size = 14f, Color4? color = null, Color4? haloColor = null,
        float haloWidth = 2f, VL.Lib.Mathematics.RectangleAnchor anchor = VL.Lib.Mathematics.RectangleAnchor.Center, Vector2 offset = default, bool allowOverlap = false)
        => new GlobeLabelStyle(style, attribute ?? "", float.IsFinite(size) ? Math.Max(0, size) : 0, color ?? new Color4(0, 0, 0, 1), haloColor ?? new Color4(1, 1, 1, 0.9f),
            float.IsFinite(haloWidth) ? Math.Max(0, haloWidth) : 0, Enum.IsDefined(anchor) ? anchor : VL.Lib.Mathematics.RectangleAnchor.Center,
            float.IsFinite(offset.X) && float.IsFinite(offset.Y) ? offset : Vector2.Zero, allowOverlap);

    // docs/DESIGN-DATAVIZ.md 3c and the answers of 2026-12-25: VL.Mapsui's StyleByGeometry, its pins in its order
    /// <summary>A style for each kind of geometry: points, lines and polygons each drawn in their own.</summary>
    /// <remarks>For a layer that holds more than one kind. A kind whose pin is unconnected is not drawn, and the layer's Error Message says so.</remarks>
    /// <param name="point">How points are drawn: a MarkerStyle, an IconStyle, any style.</param>
    /// <param name="line">How lines are drawn: their colour, width and dashes.</param>
    /// <param name="polygon">How polygons are drawn: their fill and outline.</param>
    [return: Pin(Name = "Output")]
    public static GlobeStyle StyleByGeometry(GlobeStyle? point = null, GlobeStyle? line = null, GlobeStyle? polygon = null)
        => new GlobeGeometryStyle(point, line, polygon);

    // A dash needs one positive length and no negative one, else the line is solid (VL.Mapsui's MakePen: an all-zero
    // pattern would draw nothing); more than eight numbers are not drawn as dashes either (the shader's limit, said in
    // the layer's Error Message)
    internal static float[] Dashes(IEnumerable<float>? lineDash)
    {
        var d = lineDash?.ToArray() ?? Array.Empty<float>();
        return d.Length == 0 || d.Any(x => x < 0 || !float.IsFinite(x)) || d.Sum() <= 0 ? Array.Empty<float>() : d;
    }
}

// What a shape layer drew but may look wrong (invalid, past the Mercator limit): into vvvv's log once per change, not
// onto the node (2026-12-25)
internal sealed class LayerNote
{
    readonly Microsoft.Extensions.Logging.ILogger? _logger;
    string _said = "";
    internal LayerNote(Microsoft.Extensions.Logging.ILogger? logger) => _logger = logger;
    internal string Last => _said;

    internal void Say(string name, string note)
    {
        if (note == _said) return;
        _said = note;
        if (note.Length > 0 && _logger is not null)
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_logger, "{Layer}: {Note}", name, note);
    }
}

/// <summary>Features drawn on the globe in one style.</summary>
/// <remarks>Put Output into Globe's or GlobeWindow's Layers.</remarks>
[ProcessNode(Name = "FeatureLayer", Category = "Globe.Layers")]
public sealed class GlobeFeatureLayerNode : IDisposable
{
    readonly GlobeLayer _layer = new();
    readonly NodeWarning _warning;
    readonly LayerNote _note;

    public GlobeFeatureLayerNode(NodeContext nodeContext) { _warning = new NodeWarning(nodeContext); _note = new LayerNote(nodeContext.GetLogger()); }
    // tests: no editor to warn in, no log
    internal GlobeFeatureLayerNode() { _warning = new NodeWarning(null); _note = new LayerNote(null); }

    /// <param name="success">False when some features have no geometry to draw.</param>
    /// <param name="errorMessage">How many were not drawn and why; empty when all were.</param>
    /// <param name="features">The features to draw, in longitude and latitude.</param>
    /// <param name="style">How to draw them. Unconnected gives a default style.</param>
    /// <param name="opacity">0 to 1.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="attribution">The credit the data's source requires, shown bottom right of the view - e.g. © OpenStreetMap contributors for data from OSM.</param>
    /// <param name="enabled">Hides the layer while off.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(out bool success, out string errorMessage,
        IEnumerable<IFeature>? features = null, GlobeStyle? style = null, float opacity = 1f, string name = "Features", string attribution = "", bool enabled = true)
    {
        var resolved = GlobeStyle.Resolve(style);
        _layer.Attribution = attribution ?? "";
        // the features Pick can hand back: the ones whose geometry is drawn, in the same order
        var all = features?.ToList() ?? new List<IFeature>();
        // each feature's geometry as the layer can draw it (SRID, validity, the poles: GlobeLayer.Drawable); the feature
        // itself is kept as given, so Pick hands back the user's own
        var (geometries, index, prepared, note) = _layer.PrepareOnce(all.Select(f => f?.Geometry).ToList());
        _note.Say(name, note);
        var kept = index.Select(i => all[i]).ToList();
        List<FeatureLook>? looks = null;
        string noLook = "";
        if (resolved.IsDataDriven)
        {
            // a data-driven style: each feature's look; one without (its attribute missing, its kind unstyled) is not
            // drawn, and counted
            (kept, var drawnGeometries, looks, noLook) = GlobeLayer.LooksOf(kept, geometries, GlobeLayer.Faded(resolved, opacity), all.Count);
            geometries = drawnGeometries;
        }
        _layer.Set(geometries, style, enabled, name, opacity);
        _layer.Looks = looks;
        _layer.Features = kept;
        var message = string.Join("; ", new[]
        {
            prepared.Replace("not drawn: empty", "not drawn: no geometry"),
            noLook,
            resolved.Problem,
        }.Where(m => m.Length > 0));
        Outcome.Set(_warning.Show(message), out success, out errorMessage);
        return _layer;
    }

    public void Dispose() => _warning.Dispose();
}

/// <summary>Shapes drawn on the globe in one style - the shortcut when there are no attributes.</summary>
/// <remarks>Put Output into Globe's or GlobeWindow's Layers.</remarks>
[ProcessNode(Name = "Geometry", Category = "Globe.Layers")]
public sealed class GlobeGeometryLayerNode : IDisposable
{
    readonly GlobeLayer _layer = new();
    readonly NodeWarning _warning;
    readonly LayerNote _note;

    public GlobeGeometryLayerNode(NodeContext nodeContext) { _warning = new NodeWarning(nodeContext); _note = new LayerNote(nodeContext.GetLogger()); }
    // tests: no editor to warn in, no log
    internal GlobeGeometryLayerNode() { _warning = new NodeWarning(null); _note = new LayerNote(null); }

    /// <param name="success">False when some geometries are null or empty, or the style reads attributes.</param>
    /// <param name="errorMessage">How many were not drawn and why; empty when all were.</param>
    /// <param name="geometries">The shapes to draw, in longitude and latitude.</param>
    /// <param name="style">How to draw them. Unconnected gives a default style.</param>
    /// <param name="opacity">0 to 1.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="attribution">The credit the data's source requires, shown bottom right of the view.</param>
    /// <param name="enabled">Hides the layer while off.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(out bool success, out string errorMessage,
        IEnumerable<Geometry>? geometries = null, GlobeStyle? style = null, float opacity = 1f, string name = "Geometry", string attribution = "", bool enabled = true)
    {
        _layer.Attribution = attribution ?? "";
        var all = geometries?.ToList() ?? new List<Geometry>();
        var (drawn, _, prepared, note) = _layer.PrepareOnce(all.Cast<Geometry?>().ToList());
        _note.Say(name, note);
        _layer.Set(drawn, style, enabled, name, opacity);
        // a style that reads attributes (StyleByValue, StyleByCategory, Extrusion): geometries have none - drawn in its
        // plain colours, and said, so the user is sent to FeatureLayer rather than left wondering
        var resolved = GlobeStyle.Resolve(style);
        string noStyle = "";
        if (resolved.ByGeometry is not null && !resolved.ReadsAttributes)
        {
            // StyleByGeometry reads no attribute: each shape in its kind's style, as FeatureLayer draws it
            var bare = drawn.Select(g => (IFeature)new NetTopologySuite.Features.Feature(g, null)).ToList();
            var (_, geometriesDrawn, looks, why) = GlobeLayer.LooksOf(bare, drawn, GlobeLayer.Faded(resolved, opacity), all.Count);
            _layer.Geometries = geometriesDrawn;
            _layer.Looks = looks;
            noStyle = why;
        }
        var message = resolved.ReadsAttributes ? "the style reads attributes; geometries have none - use FeatureLayer"
            : string.Join("; ", new[] { prepared, noStyle, resolved.Problem }.Where(m => m.Length > 0));
        Outcome.Set(_warning.Show(message), out success, out errorMessage);
        return _layer;
    }

    public void Dispose() => _warning.Dispose();
}

// VectorTiles (ROADMAP 4c): vector tiles fetched as the globe needs them, drawn by the GPU
// (docs/DESIGN-GPU-VECTOR.md: geometry built once per tile, drawn every frame, lines a constant width on
// screen), measured against MapLibre's own render tests (MapLibreGpuRenderFacts).
//
// A source and an optional style since 2026-12-17 (docs/DESIGN-NODES-2.md, the user: vector tiles are a
// format, "它并不等于 Victor-Tiles 本身"). Until then the node took a MapLibre style only, and with none
// connected drew nothing and said so only in an output nobody had wired - a user saw one blue window. Now,
// as QGIS's vector tile connection (a Source URL and an optional Style URL) and as OpenLayers, ArcGIS and
// Cesium for Unreal draw a source with no style: the tiles in plain colours (a VectorStyle), every source
// layer; a MapLibre style is the full path, and the URL then replaces the style's own vector source.
// What the subset cannot draw is left out and logged, not an error.

/// <summary>Vector tiles on the globe: OpenFreeMap's OpenStreetMap by default, or any other server's, plain or in a MapLibre style.</summary>
/// <remarks>Switch Enabled on to fetch. URL takes a {z}/{x}/{y}.pbf template or a TileJSON address. Without a Style the tiles are drawn in the Vector Style's colours. Show the Attribution.</remarks>
[ProcessNode(Name = "VectorTiles", Category = "Globe.Layers")]
public sealed class GlobeVectorTilesNode : IDisposable
{
    readonly GlobeLayer _layer = new();
    readonly NodeWarning _warning;
    readonly Microsoft.Extensions.Logging.ILogger? _logger;
    Engine.VectorTiles.VectorTileService? _service;
    // the service drawn until _service's style has loaded: changing a style (a Set... node) does not blank the layer
    Engine.VectorTiles.VectorTileService? _previous;
    MapLibreStyle? _loadedRead;   // the reader's value behind the style _service loads
    (string Url, MapLibreStyle? Style, GlobeStyle? Plain, string Cache) _key = ("\0", null, null, "");
    int _loggedVersion = -1;
    // the default style is checked against the first tiles: none of its source layers in them = another schema
    bool _checkSchema, _fellBack;

    public GlobeVectorTilesNode(NodeContext nodeContext)
    {
        _warning = new NodeWarning(nodeContext);
        _logger = nodeContext.GetLogger();
    }

    // tests: no editor to warn in, no log
    internal GlobeVectorTilesNode() => _warning = new NodeWarning(null);

    /// <param name="attribution">The credit the tiles' server requires.</param>
    /// <param name="success">False when the style or the tiles failed to load.</param>
    /// <param name="errorMessage">What failed; empty when nothing did.</param>
    /// <param name="url">A {z}/{x}/{y}.pbf template or a TileJSON address. Empty: the Style's own tiles, or OpenFreeMap's.</param>
    /// <param name="style">A MapLibre style from MapLibreStyle (URL) or (File). Unconnected: OpenFreeMap's Liberty, the OpenStreetMap look.</param>
    /// <param name="vectorStyle">Plain colours instead of a style, when Style is unconnected.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="cache">Where its tiles are kept, from TileCache. Unconnected: the default folder.</param>
    /// <param name="enabled">Fetches and draws while on.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(out string attribution, out bool success, out string errorMessage,
        [Pin(Name = "URL")] string url = "", MapLibreStyle? style = null, GlobeStyle? vectorStyle = null,
        string name = "VectorTiles", GlobeTileCache? cache = null, bool enabled = false)
    {
        cache ??= GlobeTileCache.Default;
        TileCacheJanitor.Tend(cache);
        url = (url ?? "").Trim();
        // another source, style, colours or cache starts over; the tiles come back from the disk cache
        var key = (url, style, style is null ? vectorStyle : null, cache.Key);
        if (!Equals(key, _key))
        {
            _key = key;
            _fellBack = false;
            // three looks, in order (2026-12-17): the Style wired; plain colours when a Vector Style is wired instead;
            // else the default style, Liberty - on the user's URL too, as long as its tiles are OpenMapTiles'
            _checkSchema = style is null && vectorStyle is null;
            Rebuild(url, style, _checkSchema ? null : GlobeStyle.Resolve(vectorStyle), cache);
        }
        else if (_checkSchema && !_fellBack && _service?.Document is { } shown
                 && Engine.VectorTiles.VectorTilesStyles.OtherSchema(shown, out var seen))
        {
            // the tiles have none of the layers Liberty reads: draw them plain rather than not at all
            _fellBack = true;
            _checkSchema = false;
            if (_logger is not null)
                Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_logger, "VectorTiles {Name}: the tiles at {Url} are not OpenMapTiles' schema (layers {Layers}) - drawn in plain colours; connect a Style for them",
                    name, url, string.Join(", ", seen));
            Rebuild(url, null, Engine.VectorTiles.VectorTilesStyles.Plain, cache);
        }
        if (enabled) _service!.Start();
        if (_previous is not null && (_service!.Document is not null || _service.Error.Length > 0 || !enabled))
        {
            _previous.Dispose();
            _previous = null;
        }
        _layer.Set(null, null, enabled, name);
        _layer.Vector = _previous ?? _service;
        attribution = _service!.Attribution;
        // what the style draws and skips, once it has come: for the log, not an output
        if (_logger is not null && _service.Document is { } doc && _service.Version != _loggedVersion)
        {
            _loggedVersion = _service.Version;
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_logger!, "VectorTiles {Name}: {Layers} layers drawn, {Skipped} parts of the style skipped", name, doc.Layers.Count, doc.Skipped.Count);
        }
        // a Vector Style that cannot draw (IconStyle with no picture) is said, as on Geometry and FeatureLayer
        var problem = style is null && vectorStyle is not null ? GlobeStyle.Resolve(vectorStyle).Problem : "";
        Outcome.Set(_warning.Show(enabled ? string.Join("; ", new[] { _service.Error, problem }.Where(m => m.Length > 0)) : ""), out success, out errorMessage);
        return _layer;
    }

    void Rebuild(string url, MapLibreStyle? style, GlobeVectorStyle? plain, GlobeTileCache cache)
    {
        var old = _service;
        // any change of style or source: the old one is drawn until the new one has loaded (a Set... node, a
        // Read, the Style Editor's save); the same style changed by Set... nodes also takes its JSON, no fetch
        var sameSource = style is not null && old is { Document: not null } && ReferenceEquals(_loadedRead, style.Read);
        if (old is { Document: not null }) { _previous?.Dispose(); _previous = old; }
        else old?.Dispose();   // not loaded yet (changes in quick succession): the one drawn stays
        _loggedVersion = -1;
        var source = url.Length > 0 ? url : Engine.VectorTiles.VectorTilesStyles.DefaultSource;
        _service = style is not null
            ? new Engine.VectorTiles.VectorTileService(style.Read.Source, cache)
                {
                    SourceOverride = url.Length > 0 ? url : null, Edits = style.Edits,
                    Prefetched = sameSource ? old!.RawStyle
                        : style.Read.Source == Engine.VectorTiles.VectorTilesStyles.DefaultStyleName ? Engine.VectorTiles.VectorTilesStyles.DefaultStyle() : null,
                }
            : plain is not null
                ? new Engine.VectorTiles.VectorTileService("tiles:" + source, Engine.VectorTiles.VectorTilesStyles.PlainStyle(source, plain), cache)
                    { Images = GlobeNode.IconImages(plain) }
                : new Engine.VectorTiles.VectorTileService(Engine.VectorTiles.VectorTilesStyles.DefaultStyleName, Engine.VectorTiles.VectorTilesStyles.DefaultStyle(), cache)
                    { SourceOverride = url.Length > 0 ? url : null };
        _loadedRead = style?.Read;
    }

    // tests: whether the node fell back from the default style to plain colours
    internal bool FellBack => _fellBack;

    public void Dispose() { _service?.Dispose(); _previous?.Dispose(); _warning.Dispose(); }
}
