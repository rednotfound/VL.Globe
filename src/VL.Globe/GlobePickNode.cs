using System;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Features;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;

namespace VL.Globe;

// ROADMAP 0.1 item 4 (2026-11-23), VL.Mapsui's Pick on the globe: it answers about a position, not a
// click - wire GlobeWindow's Cursor in for a continuous answer, put a S+H after it for a click (Mapsui's
// reasoning, PickNode.cs there). The arithmetic is Engine/Camera/Picking.cs.

/// <summary>Finds the feature under a point of the screen: the topmost one a FeatureLayer, Geometry or VectorTiles layer draws there.</summary>
/// <remarks>
/// Wire GlobeWindow's View and Cursor, and the layers that go into its Input.
/// Reports continuously; to report on click, put a S+H after it, gated on a button.
/// </remarks>
[ProcessNode(Name = "Pick", Category = "Globe")]
public sealed class GlobePickNode
{
    // vector tiles decoded for picking, the last few (ROADMAP 6d)
    readonly Engine.Camera.VectorPicker _vectors = new();
    readonly Microsoft.Extensions.Logging.ILogger _logger;
    string _logged = "";

    public GlobePickNode(NodeContext nodeContext) => _logger = nodeContext.GetLogger();

    /// <param name="view">From GlobeWindow or GlobeCamera.</param>
    /// <param name="input">The layers to look in - what goes into GlobeWindow's Input.</param>
    /// <param name="position">The cursor in projection space - GlobeWindow's Cursor.</param>
    /// <param name="tolerance">Pixels round the cursor that still hit a line or a point.</param>
    /// <param name="hit">True when a feature is under the cursor.</param>
    /// <param name="layer">The name of the layer it is in; for vector tiles the style layer's id.</param>
    /// <param name="coordinate">Longitude (X) and latitude (Y) under the cursor, in degrees.</param>
    // Feature, not IFeature (2026-11-25): VL never downcasts, so an IFeature output did not link to
    // VL.NetTopologySuite's GetAttribute/Split; the family outputs Feature everywhere, as VL.Mapsui's Pick
    // (the survey: the vvvv-node-design skill, references/shared-data-types.md)
    [return: Pin(Name = "Output")]
    public Feature? Update(out bool hit, out string layer, out NetTopologySuite.Geometries.Coordinate coordinate,
        GlobeView? view = null, GlobeLayer? input = null, Vector2 position = default, float tolerance = 4f)
    {
        hit = false; layer = ""; coordinate = new NetTopologySuite.Geometries.Coordinate(0, 0);
        double longitude, latitude;
        if (view is null || input is null) return null;
        if (Engine.Camera.Picking.Pick(view, input, position.X, position.Y, tolerance, _vectors) is not { } p) return null;
        hit = true;
        layer = p.Layer;
        longitude = p.Longitude; latitude = p.Latitude;
        coordinate = new NetTopologySuite.Geometries.Coordinate(longitude, latitude);
        // what is under the cursor, into the log once per change (2026-11-29, the user: a way to tell which building)
        var a = p.Feature.Attributes;
        string Get(string name) => a?.Exists(name) == true ? a[name]?.ToString() ?? "" : "";
        var text = $"{layer} id {Get("$id")}" + (Get("render_height") is { Length: > 0 } h ? $", {Get("render_min_height")}-{h} m" : "")
            + $" at {latitude:F5}/{longitude:F5}";
        if (text != _logged) { _logged = text; Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_logger, "Globe pick: {Pick}", text); }
        return p.Feature;
    }
}
