using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using VL.Core.Import;
using VL.Globe.Engine.Camera;

namespace VL.Globe;

// Lights (docs/DESIGN-LIGHT.md, docs/DESIGN-NODES-3.md): a Stride entity with a LightComponent, handed out as a
// GlobeLight for the Environment pin of Globe/GlobeWindow. The type is the point (the user, 2026-12-21: a light that fits
// both Scene and Environment is two ways to do one thing): a GlobeLight links to Environment only, as deck.gl's lights
// are effects and not layers, and Cesium's scene.light takes a Light. Globe hangs the entity under its own, so Stride
// lights the user's models in Scene by it, and the buildings are lit by this light and no other. Category Globe.Lights
// as Stride.Lights; pins in the order of vvvv's DirectionalLight: what sets the direction, Color, Intensity, Enabled
// last. Intensity is Stride's (1, as vvvv's DirectionalLight); the buildings take 1 as GL JS's 0.5.

/// <summary>A light for the Environment of Globe or GlobeWindow: the buildings and the models in Scene are lit by it.</summary>
public sealed class GlobeLight
{
    internal GlobeLight(Entity entity) => Entity = entity;

    /// <summary>The Stride light entity Globe puts into its scene.</summary>
    internal Entity Entity { get; }

    public override string ToString() => "GlobeLight " + Entity.Name;
}

/// <summary>The sun as a directional light, where it stands at a date and time.</summary>
/// <remarks>Connect Light to Environment of GlobeWindow or Globe: your models in Scene are lit too. Unconnected Date Time follows the clock.</remarks>
[ProcessNode(Name = "SunLight", Category = "Globe.Lights")]
public sealed class SunLightNode
{
    readonly LightDirectional _type = new();
    readonly LightComponent _light;
    readonly Entity _entity = new("Sun");
    readonly GlobeLight _output;

    public SunLightNode()
    {
        _light = new LightComponent { Type = _type };
        _entity.Add(_light);
        _output = new GlobeLight(_entity);
    }

    /// <param name="dateTime">The moment, in UTC (a local time is converted). Unconnected: now.</param>
    /// <param name="color">The light's colour. Unconnected: white.</param>
    /// <param name="intensity">As Stride's lights: 1 is vvvv's DirectionalLight's default.</param>
    /// <param name="castShadows">The buildings and Stride's models cast shadows.</param>
    /// <param name="enabled">Off: the scene has no sun.</param>
    // Cast Shadows (Mapbox's cast-shadows) on by default (2026-11-24, the user: "我对影子很在意"): it is
    // Stride's own switch on the light, so Stride shadows the user's models too and the Globe its buildings
    [return: Pin(Name = "Light")]
    public GlobeLight Update(DateTime? dateTime = null, Color4? color = null, float intensity = 1f, bool castShadows = true, bool enabled = true)
    {
        if (_type.Shadow.Enabled != castShadows) _type.Shadow.Enabled = castShadows;
        var c = color ?? Color4.White;
        if (_type.Color is not ColorRgbProvider rgb || rgb.Value != c.ToColor3())
            _type.Color = new ColorRgbProvider(c.ToColor3());
        _light.Intensity = Math.Max(0, intensity);
        _light.Enabled = enabled;
        _entity.Transform.Rotation = Towards(SunPosition.Direction(dateTime ?? DateTime.UtcNow));
        return _output;
    }

    /// <summary>The rotation that turns a light's -Z (the way Stride's light travels) away from <paramref name="towardsLight"/>.</summary>
    internal static Quaternion Towards(Vector3 towardsLight)
    {
        var to = Vector3.Normalize(towardsLight);
        float d = Vector3.Dot(Vector3.UnitZ, to);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f) return Quaternion.RotationY(MathUtil.Pi);
        var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, to));
        return Quaternion.RotationAxis(axis, MathF.Acos(Math.Clamp(d, -1f, 1f)));
    }
}

// MapLibre's style `light` as a node (docs/DESIGN-LIGHT.md, decided 2026-11-24, built 2026-12-21): position
// [1.15, 210, 30] = radial, azimuth (clockwise from the top of the viewport or from north), polar angle (from straight
// up); anchor viewport (its default) or map. The style spec's words for position: "[r, a, p] ... a indicates the position
// of the light relative to 0 deg (0 deg when light.anchor is set to viewport corresponds to the top of the viewport, or 0
// deg when light.anchor is set to map corresponds to due north, and degrees proceed clockwise)". Angles in cycles here
// (the family's rule). The radial is GL JS's shading constant, not a pin: the buildings' shader keeps it.
// The direction is computed at draw time from GlobeCamera's frame (a TransformLink, as GlobePositionComponent), so no
// Camera pin: Stride then lights the user's models by the same light, and the buildings read it back from the scene.
// With no light in the scene the buildings are lit as by this node at its defaults (VectorRenderer.DefaultLight) -
// the user's choice A, 2026-12-21: no second, hidden rule.

/// <summary>What a light's direction is measured from: the screen's top or north (DirectionalLight, Hillshade).</summary>
public enum GlobeLightAnchor
{
    /// <summary>The top of the screen: the light turns with the camera.</summary>
    Viewport,
    /// <summary>North: the light stays over the map while the camera turns.</summary>
    Map,
}

/// <summary>A directional light given as MapLibre gives it: around from the screen's top or from north, down from straight up.</summary>
/// <remarks>Connect Light to Environment of GlobeWindow or Globe. At its defaults it is the light the buildings have without one.</remarks>
[ProcessNode(Name = "DirectionalLight", Category = "Globe.Lights")]
public sealed class DirectionalLightNode
{
    internal const float DefaultAzimuth = 210f / 360f, DefaultPolarAngle = 30f / 360f;

    readonly LightDirectional _type = new();
    readonly LightComponent _light;
    readonly Entity _entity = new("Light");
    readonly GlobeLightLink _link;
    readonly GlobeLight _output;

    public DirectionalLightNode()
    {
        _light = new LightComponent { Type = _type };
        _entity.Add(_light);
        _type.Shadow.Enabled = false;
        _link = new GlobeLightLink(_entity);
        _entity.Transform.TransformLink = _link;
        _output = new GlobeLight(_entity);
    }

    /// <param name="azimuth">Where the light comes from, clockwise, in cycles: 0 the top of the screen (Viewport) or north (Map).</param>
    /// <param name="polarAngle">Down from straight up, in cycles: 0 overhead, 0.25 at the horizon.</param>
    /// <param name="anchor">Viewport: the light turns with the camera. Map: it stays over the map.</param>
    /// <param name="color">The light's colour. Unconnected: white.</param>
    /// <param name="intensity">As Stride's lights: 1 is vvvv's DirectionalLight's default.</param>
    /// <param name="castShadows">The buildings and Stride's models cast shadows.</param>
    /// <param name="enabled">Off: the scene has no such light.</param>
    // Cast Shadows off by default, unlike SunLight: at its defaults this node is the light the buildings have without
    // one, which casts none (MapLibre's light casts none either)
    [return: Pin(Name = "Light")]
    public GlobeLight Update(float azimuth = DefaultAzimuth, float polarAngle = DefaultPolarAngle, GlobeLightAnchor anchor = GlobeLightAnchor.Viewport,
        Color4? color = null, float intensity = 1f, bool castShadows = false, bool enabled = true)
    {
        if (_type.Shadow.Enabled != castShadows) _type.Shadow.Enabled = castShadows;
        var c = color ?? Color4.White;
        if (_type.Color is not ColorRgbProvider rgb || rgb.Value != c.ToColor3())
            _type.Color = new ColorRgbProvider(c.ToColor3());
        _light.Intensity = Math.Max(0, intensity);
        _light.Enabled = enabled;
        _link.Azimuth = azimuth;
        _link.PolarAngle = polarAngle;
        _link.Anchor = anchor;
        return _output;
    }
}

/// <summary>The rotation of a DirectionalLight's entity, from this frame's camera at draw time.</summary>
internal sealed class GlobeLightLink(Entity entity) : TransformLink
{
    internal volatile float Azimuth = DirectionalLightNode.DefaultAzimuth, PolarAngle = DirectionalLightNode.DefaultPolarAngle;
    internal volatile GlobeLightAnchor Anchor;
    GlobeCameraFrame? _frame;

    public override void ComputeMatrix(bool recursive, out Matrix matrix)
    {
        var frame = FindFrame();
        // without GlobeCamera (vvvv's OrbitCamera): measured at longitude 0, latitude 0, the screen's top north
        var (eye, up) = frame?.View is { } view ? (frame.Eye, view.Pose().up) : (new D3(0, 0, 1), new D3(0, 1, 0));
        matrix = Matrix.RotationQuaternion(SunLightNode.Towards(GlobeLightDirection.Towards(Azimuth, PolarAngle, Anchor, eye, up)));
    }

    GlobeCameraFrame? FindFrame()
    {
        var cached = _frame;
        if (cached?.Entity?.Scene is not null) return cached;
        var scene = entity.Scene;
        while (scene?.Parent is { } parent) scene = parent;
        return _frame = scene is null ? null : GlobePositionLink.Search(scene);
    }
}

internal static class GlobeLightDirection
{
    /// <summary>Towards a light at an azimuth and polar angle (cycles) over the ground under the eye, in the globe's axes.</summary>
    /// <param name="viewUp">The screen's top in the globe's axes (Viewport): its part along the ground is the azimuth's 0.</param>
    internal static Vector3 Towards(float azimuth, float polarAngle, GlobeLightAnchor anchor, D3 eye, D3 viewUp)
    {
        var p = eye.Length > 1e-12 ? eye.Normalized : new D3(0, 0, 1);
        var (_, north) = GlobeView.Frame(p);
        var top = north;
        if (anchor == GlobeLightAnchor.Viewport)
        {
            var along = viewUp - p * D3.Dot(viewUp, p);
            if (along.Length > 1e-9) top = along.Normalized;   // looking straight down with the screen's top... always along; else north
        }
        var right = D3.Cross(top, p);
        double a = azimuth * 2 * Math.PI, z = polarAngle * 2 * Math.PI;
        var d = (top * Math.Cos(a) + right * Math.Sin(a)) * Math.Sin(z) + p * Math.Cos(z);
        return d.Normalized.ToVector3();
    }
}
