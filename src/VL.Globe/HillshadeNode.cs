using System;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Globe.Engine.Gpu;

namespace VL.Globe;

// Hillshade (docs/DESIGN-HILLSHADE.md, the user chose shape B on 2026-12-17): MapLibre's hillshade layer - its
// paint properties and defaults, its methods - as a layer of the Input, its heights from a Terrain of its own
// (MapLibre's hillshade names its raster-dem source). Wired to the same Mapterhorn node as the window's Terrain
// it shares the window's DEM tiles; alone it shades a smooth globe. It fetches nothing itself - its Terrain node
// does, under that node's Enabled - so it is on by default, as Geometry.

/// <summary>How a hillshade turns slopes into light and shade (MapLibre's hillshade-method).</summary>
public enum HillshadeMethod
{
    /// <summary>MapLibre's default: shade by how a slope faces the light, stronger on steeper ground.</summary>
    Standard = 0,
    /// <summary>GDAL's default: the light's angle on the surface; flat ground is lit too.</summary>
    Basic = 4,
    /// <summary>GDAL's combined: shade grows with the slope.</summary>
    Combined = 1,
    /// <summary>GDAL's Igor: shades less, keeps the map under it readable.</summary>
    Igor = 2,
}

/// <summary>How a layer is laid over what is drawn under it.</summary>
public enum GlobeBlendMode
{
    /// <summary>Painted over it, as MapLibre draws every layer.</summary>
    Normal,
    /// <summary>Scales the colours under it: darker where it is dark, brighter where it is light; they stay readable.</summary>
    Multiply,
}

/// <summary>Where a layer is drawn among the layers under it.</summary>
public enum LayerSlot
{
    /// <summary>Over everything under it in the Input.</summary>
    Top,
    /// <summary>Inside the VectorTiles style under it: over its land and water, under its roads, buildings and labels.</summary>
    Middle,
}

/// <summary>What a hillshade's light direction is relative to.</summary>
public enum HillshadeAnchor
{
    /// <summary>The screen: 0 is its top, whichever way the globe is turned.</summary>
    Viewport,
    /// <summary>North: the light stays put as the view turns.</summary>
    Map,
}

/// <summary>Shades the relief: slopes facing away from the light darker, facing it lighter, from a terrain's heights.</summary>
/// <remarks>Connect a Mapterhorn or XyzTerrain node; the same one as GlobeWindow's Terrain shares its tiles. Put it over the basemap in a Group.</remarks>
[ProcessNode(Name = "Hillshade", Category = "Globe.Layers")]
public sealed class HillshadeNode : IDisposable
{
    readonly GlobeLayer _layer = new() { Name = "Hillshade" };
    readonly NodeWarning _warning;

    public HillshadeNode(NodeContext nodeContext) => _warning = new NodeWarning(nodeContext);
    // tests: no editor to warn in
    internal HillshadeNode() => _warning = new NodeWarning(null);

    public void Dispose() => _warning.Dispose();

    // 335 degrees in cycles, MapLibre's hillshade-illumination-direction; 45 degrees its -altitude
    const float DefaultDirection = 335f / 360f, DefaultAltitude = 45f / 360f;

    /// <param name="success">False when no Terrain is connected.</param>
    /// <param name="errorMessage">What is missing; empty when nothing is.</param>
    /// <param name="terrain">The heights to shade, from Mapterhorn or XyzTerrain.</param>
    /// <param name="intensity">0 to 1: how strong the shading is.</param>
    /// <param name="direction">Where the light comes from, in cycles clockwise; 0 is the top (Viewport) or north (Map).</param>
    /// <param name="method">How slopes become light and shade.</param>
    /// <param name="blendMode">Normal paints the shade over the map; Multiply darkens and brightens the map's own colours.</param>
    /// <param name="slot">Top: over everything under it. Middle: inside the VectorTiles style under it, under its roads and labels.</param>
    /// <param name="altitude">The light's height above the horizon, in cycles (0.25 overhead); Basic and Combined only.</param>
    /// <param name="anchor">Whether Direction turns with the view (Viewport) or stays with north (Map).</param>
    /// <param name="shadowColor">The colour of slopes facing away from the light. Unconnected: black.</param>
    /// <param name="highlightColor">The colour of slopes facing the light. Unconnected: white.</param>
    /// <param name="accentColor">The colour that marks steep ground, Standard only. Unconnected: black.</param>
    /// <param name="opacity">0 to 1, over the layers under it.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="enabled">Draws while on.</param>
    [return: Pin(Name = "Output")]
    public GlobeLayer Update(out bool success, out string errorMessage,
        GlobeTerrain? terrain = null, float intensity = 0.5f, float direction = DefaultDirection, HillshadeMethod method = HillshadeMethod.Standard,
        GlobeBlendMode blendMode = GlobeBlendMode.Normal, LayerSlot slot = LayerSlot.Top,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] float altitude = DefaultAltitude,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] HillshadeAnchor anchor = HillshadeAnchor.Viewport,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] Color4? shadowColor = null,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] Color4? highlightColor = null,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] Color4? accentColor = null,
        float opacity = 1f, string name = "Hillshade", bool enabled = true)
    {
        // the same paint object while nothing changes: VL compares by identity downstream
        var paint = new HillshadePaint(intensity, direction * 360f, altitude * 360f, anchor == HillshadeAnchor.Viewport,
            shadowColor, highlightColor, accentColor, method, Math.Clamp(opacity, 0f, 1f), blendMode == GlobeBlendMode.Multiply);
        if (paint != _layer.Hillshade) _layer.Hillshade = paint;
        _layer.Shade = terrain;
        _layer.Slot = slot;
        _layer.Opacity = Math.Clamp(opacity, 0f, 1f);
        _layer.Enabled = enabled;
        _layer.Name = name ?? "";
        // the heights' credit wherever they are shown; a Terrain switched off shows nothing and needs none
        _layer.Attribution = terrain is { Enabled: true } ? terrain.Attribution : "";
        Outcome.Set(_warning.Show(enabled && terrain is null ? "no Terrain connected" : ""), out success, out errorMessage);
        return _layer;
    }
}
