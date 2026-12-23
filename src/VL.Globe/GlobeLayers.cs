using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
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

/// <summary>How a vector layer is drawn: fill, line colour and width in pixels.</summary>
public sealed record GlobeVectorStyle(Color4 FillColor, Color4 LineColor, float LineWidth)
{
    internal static readonly GlobeVectorStyle Default = new(new Color4(1, 0, 0, 0.3f), new Color4(1, 0, 0, 1), 2f);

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

    internal bool IsDataDriven => ByFeature is not null || Height is not null;

    /// <summary>The look of <paramref name="feature"/>, or null when it is not drawn.</summary>
    internal FeatureLook? LookOf(IFeature feature)
    {
        FeatureLook look;
        if (ByFeature is { } by)
        {
            if (by(feature) is not { } l) return null;
            look = l with { Fill = Faded(l.Fill, Fade), Line = Faded(l.Line, Fade) };
        }
        else look = new FeatureLook(FillColor, LineColor, LineWidth);
        if (Height is { } height)
        {
            if (height(feature) is not { } metres) return null;
            look = look with { Height = metres };
        }
        return look;
    }

    static Color4 Faded(Color4 c, float o) => new(c.R, c.G, c.B, c.A * o);

    // a hand-written ToString: the generated one would print the delegates
    public override string ToString() => IsDataDriven ? "VectorStyle (by feature)" : $"VectorStyle {FillColor} {LineColor} {LineWidth}";
}

/// <summary>One feature's look: its fill and line colour, line width in pixels, and for an extruded polygon its height in metres.</summary>
internal readonly record struct FeatureLook(Color4 Fill, Color4 Line, float Width, double? Height = null);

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

    internal void Set(IEnumerable<Geometry?>? geometries, GlobeVectorStyle? style, bool enabled, string? name, float opacity = 1f)
    {
        Geometries = geometries?.Where(g => g is { IsEmpty: false }).Select(g => g!).ToList() ?? new List<Geometry>();
        Style = Faded(style ?? GlobeVectorStyle.Default, opacity);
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
            Fade = style.Fade * o,
        };
    }

    // "2 of 5 not drawn: empty" - VL.Mapsui's shape of a partial failure (Outcome.NotDrawn there)
    internal static string NotDrawn(int some, int all, string why)
        => some == 0 ? "" : some == all && all == 1 ? $"not drawn: {why}" : $"{some} of {all} not drawn: {why}";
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
public static class GlobeStyleNodes
{
    /// <summary>Fill, line colour and line width for FeatureLayer and Geometry.</summary>
    /// <param name="fillColor">The polygon fill. Unconnected gives a translucent red.</param>
    /// <param name="lineColor">Lines and polygon outlines. Unconnected gives red.</param>
    /// <param name="lineWidth">Line width in pixels.</param>
    [return: Pin(Name = "Output")]
    public static GlobeVectorStyle VectorStyle(Color4? fillColor = null, Color4? lineColor = null, float lineWidth = 2f)
        => new(fillColor ?? GlobeVectorStyle.Default.FillColor, lineColor ?? GlobeVectorStyle.Default.LineColor, Math.Max(0, lineWidth));
}

/// <summary>Features drawn on the globe in one style.</summary>
/// <remarks>Put Output into Globe's or GlobeWindow's Layers.</remarks>
[ProcessNode(Name = "FeatureLayer", Category = "Globe.Layers")]
public sealed class GlobeFeatureLayerNode : IDisposable
{
    readonly GlobeLayer _layer = new();
    readonly NodeWarning _warning;

    public GlobeFeatureLayerNode(NodeContext nodeContext) => _warning = new NodeWarning(nodeContext);
    // tests: no editor to warn in
    internal GlobeFeatureLayerNode() => _warning = new NodeWarning(null);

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
        IEnumerable<IFeature>? features = null, GlobeVectorStyle? style = null, float opacity = 1f, string name = "Features", string attribution = "", bool enabled = true)
    {
        _layer.Attribution = attribution ?? "";
        // the features Pick can hand back: the ones whose geometry is drawn, in the same order
        var all = features?.ToList();
        var kept = all?.Where(f => f?.Geometry is { IsEmpty: false }).Select(f => f!).ToList();
        int noGeometry = (all?.Count ?? 0) - (kept?.Count ?? 0), noLook = 0;
        List<FeatureLook>? looks = null;
        if (style is { IsDataDriven: true } && kept is not null)
        {
            // a data-driven style: each feature's look; one without (its attribute missing) is not drawn, and counted
            var faded = GlobeLayer.Faded(style, opacity);
            looks = new List<FeatureLook>(kept.Count);
            var drawn = new List<IFeature>(kept.Count);
            foreach (var f in kept)
                if (faded.LookOf(f) is { } look) { looks.Add(look); drawn.Add(f); }
            noLook = kept.Count - drawn.Count;
            kept = drawn;
        }
        _layer.Set(kept?.Select(f => f.Geometry), style, enabled, name, opacity);
        _layer.Looks = looks;
        _layer.Features = kept;
        var message = string.Join("; ", new[]
        {
            GlobeLayer.NotDrawn(noGeometry, all?.Count ?? 0, "no geometry"),
            GlobeLayer.NotDrawn(noLook, all?.Count ?? 0, style?.Needs ?? ""),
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

    public GlobeGeometryLayerNode(NodeContext nodeContext) => _warning = new NodeWarning(nodeContext);
    // tests: no editor to warn in
    internal GlobeGeometryLayerNode() => _warning = new NodeWarning(null);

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
        IEnumerable<Geometry>? geometries = null, GlobeVectorStyle? style = null, float opacity = 1f, string name = "Geometry", string attribution = "", bool enabled = true)
    {
        _layer.Attribution = attribution ?? "";
        var all = geometries?.ToList();
        _layer.Set(all, style, enabled, name, opacity);
        // a style that reads attributes (StyleByValue, StyleByCategory, Extrusion): geometries have none - drawn in its
        // plain colours, and said, so the user is sent to FeatureLayer rather than left wondering
        var message = style is { IsDataDriven: true } ? "the style reads attributes; geometries have none - use FeatureLayer"
            : GlobeLayer.NotDrawn((all?.Count ?? 0) - _layer.Geometries.Count, all?.Count ?? 0, "empty");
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
    (string Url, MapLibreStyle? Style, GlobeVectorStyle? Plain, string Cache) _key = ("\0", null, null, "");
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
        [Pin(Name = "URL")] string url = "", MapLibreStyle? style = null, GlobeVectorStyle? vectorStyle = null,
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
            Rebuild(url, style, _checkSchema ? null : vectorStyle, cache);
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
        Outcome.Set(_warning.Show(enabled ? _service.Error : ""), out success, out errorMessage);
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
                : new Engine.VectorTiles.VectorTileService(Engine.VectorTiles.VectorTilesStyles.DefaultStyleName, Engine.VectorTiles.VectorTilesStyles.DefaultStyle(), cache)
                    { SourceOverride = url.Length > 0 ? url : null };
        _loadedRead = style?.Read;
    }

    // tests: whether the node fell back from the default style to plain colours
    internal bool FellBack => _fellBack;

    public void Dispose() { _service?.Dispose(); _previous?.Dispose(); _warning.Dispose(); }
}
