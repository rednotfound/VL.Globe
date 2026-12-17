using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;
using VL.Core.Import;

namespace VL.Globe;

// The /// text is the tooltip; the reasoning is here.
//
// Standing your own things on the globe (ROADMAP 0.1 item 1). Under GlobeCamera the eye is at the
// origin (camera-relative rendering), so anything placed in absolute coordinates lands on the camera.
// The first design was a transformation node taking the Camera - fine with the separate nodes, but in
// GlobeWindow the camera comes OUT of the node the placed things must go INTO: a cycle that only a
// FrameDelay breaks, and one frame late is exactly the jitter camera-relative rendering removed.
//
// So this is Cesium's way instead: the thing carries where it is (double longitude, latitude,
// height), and the subtraction of the eye happens at DRAW time. Stride computes world matrices in
// TransformProcessor.Draw, after the whole VL patch has run this frame; a TransformLink set on the
// entity is asked for its parent matrix there (TransformComponent.UpdateWorldMatrixInternal:
// World = Local x link). The link finds GlobeCamera's GlobeCameraFrame in the entity's scene - the
// camera entity is in the scene, as it must be for the Mouse - so no pin carries the camera.
//
// Shaped as VL.Stride shapes components: a process node named ...Component whose output goes into an
// entity's Components (Sphere, Model, Entity all have that pin). The entity's own Transformation is
// then the model's local transformation IN METRES: +X east, +Y up, -Z north.

// Terrain step 3 (2026-12-13): a height is above sea level or above the ground the Terrain input draws - the
// choice every 3D globe offers (Cesium HeightReference, Google's AltitudeMode, KML altitudeMode, ArcGIS
// elevationInfo); their "clamp to ground" is Ground with Height 0. Without terrain the ground is sea level, so one
// patch works with and without it.
/// <summary>What a height on the globe is measured from.</summary>
public enum GlobeHeightReference
{
    /// <summary>Metres above sea level.</summary>
    SeaLevel,
    /// <summary>Metres above the ground the Terrain input draws; sea level without terrain.</summary>
    Ground,
}

/// <summary>Where on the globe an entity stands; put it into the entity's Components.</summary>
[DefaultEntityComponentProcessor(typeof(GlobePositionProcessor))]
public sealed class GlobePosition : EntityComponent
{
    internal double Longitude, Latitude, Height;
    internal GlobeHeightReference HeightReference;
    internal float Radius = 1f;
}

/// <summary>Stands an entity on the globe at a longitude and latitude; its own Transformation is then in metres, +Y up, -Z north.</summary>
/// <remarks>Put Output into the entity's Components (Sphere, Model, Entity). Height Reference Ground stands it on the terrain.</remarks>
[ProcessNode(Name = "GlobePositionComponent", Category = "Globe")]
public sealed class GlobePositionComponentNode
{
    readonly GlobePosition _component = new();

    /// <param name="coordinate">Longitude (X) and latitude (Y) in degrees. Unconnected: 0, 0.</param>
    /// <param name="height">Metres above sea level, or above the ground with Height Reference Ground.</param>
    /// <param name="heightReference">What Height is measured from: sea level, or the ground of the Terrain input.</param>
    /// <param name="radius">The globe's radius in scene units - the same as Globe's.</param>
    // Height Reference was added after Height (2026-12-13); pins link by id, saved patches keep theirs and SeaLevel
    // is what they had
    [return: Pin(Name = "Output")]
    // one Coordinate since 2026-12-17 (docs/DESIGN-NODES-2.md), as VL.Mapsui
    public GlobePosition Update(NetTopologySuite.Geometries.Coordinate? coordinate = null, double height = 0,
        GlobeHeightReference heightReference = GlobeHeightReference.SeaLevel, float radius = 1f)
    {
        _component.Longitude = coordinate?.X ?? 0;
        _component.Latitude = coordinate?.Y ?? 0;
        _component.Height = height;
        _component.HeightReference = heightReference;
        _component.Radius = radius > 0 ? radius : 1f;
        return _component;
    }
}

/// <summary>Gives every entity with a GlobePosition the link that places it at draw time.</summary>
internal sealed class GlobePositionProcessor : EntityProcessor<GlobePosition>
{
    protected override void OnEntityComponentAdding(Entity entity, GlobePosition component, GlobePosition data)
        => entity.Transform.TransformLink = new GlobePositionLink(component);

    protected override void OnEntityComponentRemoved(Entity entity, GlobePosition component, GlobePosition data)
    {
        if (entity.Transform.TransformLink is GlobePositionLink link && link.Position == component)
            entity.Transform.TransformLink = null;
    }
}

/// <summary>The parent matrix of a GlobePosition entity: its place relative to this frame's eye.</summary>
internal sealed class GlobePositionLink(GlobePosition position) : TransformLink
{
    public GlobePosition Position { get; } = position;
    GlobeCameraFrame? _frame;   // found once, searched again when it leaves the scene

    public override void ComputeMatrix(bool recursive, out Matrix matrix)
    {
        var p = Position;
        var frame = FindFrame();
        // on the ground: read at draw time, so the entity follows the DEM as finer tiles arrive. GroundAt only reads
        // the DEM pyramid, which the Globe changes in its Update, never during the draw that calls this
        double ground = p.HeightReference == GlobeHeightReference.Ground && frame?.View?.GroundAt is { } groundAt
            ? groundAt(p.Longitude, p.Latitude) : 0;
        matrix = GlobeCoordinates.Place(Matrix.Identity, frame?.Eye, p.Longitude, p.Latitude, p.Height + ground, p.Radius);
    }

    // The GlobeCameraFrame in the same root scene; null (absolute placement, as under OrbitCamera)
    // when there is none. Called from Stride's parallel transform update: reads only, and a race on
    // the cache field at worst repeats the search.
    GlobeCameraFrame? FindFrame()
    {
        var cached = _frame;
        if (cached?.Entity?.Scene is not null) return cached;
        var scene = Position.Entity?.Scene;
        while (scene?.Parent is { } parent) scene = parent;
        return _frame = scene is null ? null : Search(scene);
    }

    internal static GlobeCameraFrame? Search(Scene scene)
    {
        foreach (var e in scene.Entities)
            if (Search(e) is { } f) return f;
        foreach (var child in scene.Children)
            if (Search(child) is { } f) return f;
        return null;
    }

    static GlobeCameraFrame? Search(Entity e)
    {
        if (e.Get<GlobeCameraFrame>() is { } f) return f;
        foreach (var t in e.Transform.Children)
            if (Search(t.Entity) is { } g) return g;
        return null;
    }
}
