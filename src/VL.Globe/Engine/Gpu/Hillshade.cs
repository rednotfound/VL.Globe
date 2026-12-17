using System;
using Stride.Core.Mathematics;

namespace VL.Globe.Engine.Gpu;

// MapLibre's hillshade layer (docs/DESIGN-HILLSHADE.md), drawn from the DEM terrain already holds: its paint
// properties with the style spec's defaults (maplibre-style-spec, layers#hillshade).
internal sealed record HillshadePaint(
    float Exaggeration = 0.5f,                 // hillshade-exaggeration, 0-1: the intensity
    float Direction = 335f,                    // hillshade-illumination-direction, degrees: where the light comes from, 0 north / the screen's top
    float Altitude = 45f,                      // hillshade-illumination-altitude, degrees (basic, combined)
    bool AnchorViewport = true,                // hillshade-illumination-anchor: viewport (default) or map
    Color4? Shadow = null,                     // hillshade-shadow-color, #000000
    Color4? Highlight = null,                  // hillshade-highlight-color, #FFFFFF
    Color4? Accent = null,                     // hillshade-accent-color, #000000
    HillshadeMethod Method = HillshadeMethod.Standard,
    float Opacity = 1f,
    bool Multiply = false)                     // not MapLibre's: the map's own colours scaled, not painted over (DESIGN-HILLSHADE 4)
{
    internal static readonly HillshadePaint Default = new();

    static Vector4 Premultiplied(Color4 c) => new(c.R * c.A, c.G * c.A, c.B * c.A, c.A);

    internal VectorRenderer.HillshadeDraw Draw() => new(
        Premultiplied(Shadow ?? new Color4(0, 0, 0, 1)),
        Premultiplied(Highlight ?? new Color4(1, 1, 1, 1)),
        Premultiplied(Accent ?? new Color4(0, 0, 0, 1)),
        new Vector4(Math.Clamp(Exaggeration, 0, 1), MathUtil.DegreesToRadians(Direction), MathUtil.DegreesToRadians(Math.Clamp(Altitude, 0, 90)), AnchorViewport ? 1 : 0),
        (float)Method, Math.Clamp(Opacity, 0, 1), Multiply: Multiply);
}
