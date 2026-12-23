using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Features;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Lib.Collections;

namespace VL.Globe;

// ROADMAP 0.1 item 4 (2026-11-23), VL.Mapsui's Pick on the globe: it answers about a position, not a
// click - wire GlobeWindow's Cursor in for a continuous answer, put a S+H after it for a click (Mapsui's
// reasoning, PickNode.cs there). The arithmetic is Engine/Camera/Picking.cs.

/// <summary>Finds the features under a point of the screen that FeatureLayer, Geometry and VectorTiles layers draw there.</summary>
/// <remarks>
/// Wire GlobeWindow's View and Cursor, and the layers that go into its Input.
/// Reports continuously; to report on click, put a S+H after it, gated on a button.
/// Features lists every feature under the cursor, topmost first; one a style draws in two layers comes once.
/// </remarks>
// Features and Layers (issue #1, 2026-12-23), as VL.Mapsui's: everything under the point, topmost first; Output,
// Hit and Layer are the first of them, as before. They stay the same objects while the same features are under the
// point - VL compares by identity, and a new spread every frame would tell every node downstream that something
// changed (Mapsui's reasoning). A vector tile feature two style layers draw comes once, with the upper layer.
[ProcessNode(Name = "Pick", Category = "Globe")]
public sealed class GlobePickNode
{
    // vector tiles decoded for picking, the last few (ROADMAP 6d)
    readonly Engine.Camera.VectorPicker _vectors = new();
    readonly Microsoft.Extensions.Logging.ILogger _logger;
    string _logged = "";
    object?[] _keys = Array.Empty<object?>();
    Feature? _result;
    string _resultLayer = "";
    Spread<Feature> _features = Spread<Feature>.Empty;
    Spread<string> _layers = Spread<string>.Empty;

    /// <summary>How many times the outputs were rebuilt.</summary>
    internal int ResultsBuilt { get; private set; }

    public GlobePickNode(NodeContext nodeContext) => _logger = nodeContext.GetLogger();
    internal GlobePickNode(Microsoft.Extensions.Logging.ILogger logger) => _logger = logger;   // for tests: VL imports only the public one

    /// <param name="view">From GlobeWindow or GlobeCamera.</param>
    /// <param name="input">The layers to look in - what goes into GlobeWindow's Input.</param>
    /// <param name="position">The cursor in projection space - GlobeWindow's Cursor.</param>
    /// <param name="tolerance">Pixels round the cursor that still hit a line or a point.</param>
    /// <param name="hit">True when a feature is under the cursor.</param>
    /// <param name="layer">The name of the layer it is in; for vector tiles the style layer's id.</param>
    /// <param name="coordinate">Longitude (X) and latitude (Y) under the cursor, in degrees.</param>
    /// <param name="features">Every feature under the cursor, topmost first; Output is the first.</param>
    /// <param name="layers">The layer of each of Features.</param>
    /// <returns>The topmost feature.</returns>
    // Feature, not IFeature (2026-11-25): VL never downcasts, so an IFeature output did not link to
    // VL.NetTopologySuite's GetAttribute/Split; the family outputs Feature everywhere, as VL.Mapsui's Pick
    // (the survey: the vvvv-node-design skill, references/shared-data-types.md)
    [return: Pin(Name = "Output")]
    public Feature? Update(out bool hit, out string layer, out NetTopologySuite.Geometries.Coordinate coordinate,
        out Spread<Feature> features, out Spread<string> layers,
        GlobeView? view = null, GlobeLayer? input = null, Vector2 position = default, float tolerance = 4f)
    {
        hit = false; layer = ""; coordinate = new NetTopologySuite.Geometries.Coordinate(0, 0);
        var found = view is null || input is null
            ? new List<Engine.Camera.Picking.Found>()
            : Engine.Camera.Picking.PickAll(view, input, position.X, position.Y, tolerance, _vectors);
        Hold(found);
        features = _features;
        layers = _layers;
        if (_result is null) return null;
        var p = found[0];
        hit = true;
        layer = _resultLayer;
        double longitude = p.Longitude, latitude = p.Latitude;
        coordinate = new NetTopologySuite.Geometries.Coordinate(longitude, latitude);
        // what is under the cursor, into the log once per change (2026-11-29, the user: a way to tell which building)
        var a = p.Feature.Attributes;
        string Get(string name) => a?.Exists(name) == true ? a[name]?.ToString() ?? "" : "";
        var text = $"{layer} id {Get("$id")}" + (Get("render_height") is { Length: > 0 } h ? $", {Get("render_min_height")}-{h} m" : "")
            + $" at {latitude:F5}/{longitude:F5}";
        if (text != _logged) { _logged = text; Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(_logger, "Globe pick: {Pick}", text); }
        return _result;
    }

    // the outputs rebuilt only when the features under the point are not those of the last frame
    void Hold(List<Engine.Camera.Picking.Found> found)
    {
        if (found.Count == _keys.Length && found.Select(f => f.Key).SequenceEqual(_keys)) return;
        _keys = found.Select(f => f.Key).ToArray();
        _result = found.Count > 0 ? found[0].Feature : null;
        _resultLayer = found.Count > 0 ? found[0].Layer : "";
        _features = found.Select(f => f.Feature).ToSpread();
        _layers = found.Select(f => f.Layer).ToSpread();
        ResultsBuilt++;
    }
}
