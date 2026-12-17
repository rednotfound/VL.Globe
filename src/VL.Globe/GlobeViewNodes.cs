using NetTopologySuite.Geometries;
using System;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Globe;

namespace VL;

// The /// text is the tooltip; the reasoning is here.
//
// ROADMAP 0.1 item 2: VL.Mapsui's ScreenToWorld, WorldToScreen and ViewportInfo, for the globe. Same
// shape - static nodes reading the view, pure maths, nothing held - with two differences a sphere
// forces:
//   - positions are in PROJECTION space (-1..1, y up), the Mouse's Position in Projection, as Drag
//     and ZoomByWheel take them; no pixel size is needed for the conversion.
//   - a screen position can miss the globe (ScreenToGlobe's Success), and a place on the globe can
//     be on its far side or behind the camera (GlobeToScreen's Visible). Mapsui's flat map has neither.
// They read the GlobeView as it is when they run: after Drag/ZoomByWheel/DragRotate if wired after
// them, which is the view the next frame is drawn from.
//
// Heights are above sea level. ScreenToGlobe reads the ground the Terrain input draws (its Height output);
// without terrain that is the sphere, at 0.

// Node round 2 (2026-12-17, docs/DESIGN-NODES-2.md): a place is ONE Coordinate, X longitude and Y latitude, as in
// VL.Mapsui since 2026-12-12 (the user chose it over two doubles); heading and tilt are in cycles, as vvvv's own
// angles (CoreLib: "Input angles are in cycles"). A Coordinate pin takes no typed value in vvvv: unconnected
// means (0, 0), said in the tooltip.

/// <summary>Converts between screen positions and longitude/latitude on a globe, and reads where it looks.</summary>
[Name("Globe")]
public static class GlobeViewNodes
{
    /// <summary>The longitude and latitude under a screen position; Success is false when it misses the globe.</summary>
    /// <param name="view">From GlobeCamera or GlobeWindow.</param>
    /// <param name="position">In projection space, -1..1 - the Mouse's Position in Projection.</param>
    /// <param name="coordinate">Longitude (X) and latitude (Y) in degrees, WGS84.</param>
    /// <param name="height">Metres above sea level of the ground there; 0 without terrain.</param>
    /// <param name="success">False when the position looks past the globe into space.</param>
    // Terrain step 3 (2026-12-13): on the ground the Terrain input draws (GlobeView.PickGround, MapLibre 6.6's raycast
    // against the DEM), so a mountainside is not read where the sight line would meet sea level behind it.
    // Height was added after Latitude; pins are linked by id, so saved patches keep their links.
    public static void ScreenToGlobe(GlobeView? view, Vector2 position, out Coordinate coordinate, out double height, out bool success)
    {
        coordinate = new Coordinate(0, 0);
        height = 0;
        success = false;
        if (view?.PickGround(view.CameraDirectionFromProjection(position.X, position.Y)) is not { } hit) return;
        var p = hit.Direction;
        coordinate = new Coordinate(Math.Atan2(p.X, p.Z) * 180 / Math.PI, Math.Asin(Math.Clamp(p.Y, -1, 1)) * 180 / Math.PI);
        height = hit.Height;
        success = true;
    }

    // GlobeWindow's own, in the NodeBrowser's advanced list only: the camera wired to its Camera pin, else the one it keeps, and that camera's view
    // (a GlobeCamera's; null for any other camera). DESIGN-NODES step 2, 2026-11-23.
    /// <summary>The camera GlobeWindow shows the globe with: the one wired to its Camera pin, else its own.</summary>
    [Smell(SymbolSmell.Advanced)]   // Hidden made it unresolvable inside VL.Globe.vl itself (2026-11-23)
    public static global::Stride.Engine.Entity? GlobeWindowCamera(global::Stride.Engine.Entity? wired, global::Stride.Engine.Entity? own, out GlobeView? view)
    {
        var camera = wired ?? own;
        view = camera?.Get<VL.Globe.Engine.Camera.GlobeCameraFrame>()?.View;
        return camera;
    }

    // Terrain step 3 (2026-12-13): the ground as a value, for what has no Height Reference of its own - ToGlobe, GlobeToScreen,
    // a label's height. The same function every pass draws the ground with (GlobeView.GroundAt).
    /// <summary>The height above sea level of the ground the Terrain input draws; 0 without terrain.</summary>
    /// <remarks>Read from the finest DEM tile loaded there, so it can change as tiles arrive.</remarks>
    /// <param name="view">From GlobeCamera or GlobeWindow.</param>
    /// <param name="coordinate">Longitude (X) and latitude (Y) in degrees. Unconnected: 0, 0.</param>
    [return: Pin(Name = "Height")]
    public static double GroundHeight(GlobeView? view, Coordinate? coordinate = null)
        => coordinate is null ? view?.GroundAt?.Invoke(0, 0) ?? 0 : view?.GroundAt?.Invoke(coordinate.X, coordinate.Y) ?? 0;

    /// <summary>Where on the screen a longitude/latitude is drawn; Visible is false behind the globe or the camera.</summary>
    /// <param name="view">From GlobeCamera or GlobeWindow.</param>
    /// <param name="position">In projection space, -1..1 inside the window, y up.</param>
    /// <param name="visible">False when the place is on the globe's far side or behind the camera. It may still be outside the window.</param>
    /// <param name="coordinate">Longitude (X) and latitude (Y) in degrees. Unconnected: 0, 0.</param>
    /// <param name="height">Metres above sea level.</param>
    public static void GlobeToScreen(GlobeView? view, out Vector2 position, out bool visible, Coordinate? coordinate = null, double height = 0)
    {
        position = Vector2.Zero;
        visible = false;
        if (view is null) return;
        double longitude = coordinate?.X ?? 0, latitude = coordinate?.Y ?? 0;
        var (eye, fwd, up) = view.Pose();
        var right = D3.Cross(fwd, up).Normalized;
        var unit = GlobeView.Unit(longitude, latitude);
        var p = unit * (view.Radius * (1 + height / GlobeCoordinates.EarthRadius));
        var d = p - eye;
        double z = D3.Dot(d, fwd);
        if (z <= 0) return;                                   // behind the camera
        position = new Vector2((float)(D3.Dot(d, right) / z * view.ProjX), (float)(D3.Dot(d, up) / z * view.ProjY));
        // hidden by the globe when the sight line from the eye meets the sphere before the point
        double b = D3.Dot(eye, d) / d.Length, c = D3.Dot(eye, eye) - view.Radius * (double)view.Radius;
        double disc = b * b - c;
        double hit = disc < 0 ? double.PositiveInfinity : -b - Math.Sqrt(disc);
        visible = !(hit > 0 && hit < d.Length * (1 - 1e-9));
    }

    /// <summary>Where a globe camera looks from and how much ground one pixel covers there.</summary>
    /// <param name="view">From GlobeCamera or GlobeWindow.</param>
    /// <param name="center">Longitude (X) and latitude (Y) of the point at the centre of the view.</param>
    /// <param name="height">Metres the camera is above the surface.</param>
    /// <param name="heading">Where the top of the view points, in cycles clockwise from north (0.25 = east).</param>
    /// <param name="tilt">How far from looking straight down, in cycles (0.25 = level).</param>
    /// <param name="resolution">Ground metres one pixel covers at the centre.</param>
    /// <param name="zoom">The web-map zoom level with that resolution - the one VL.Mapsui shows for the same ground.</param>
    public static void GlobeViewInfo(GlobeView? view, out Coordinate center, out double height,
        out double heading, out double tilt, out double resolution, out double zoom)
    {
        center = new Coordinate(0, 0);
        height = heading = tilt = resolution = zoom = 0;
        if (view is null) return;
        center = new Coordinate(view.Longitude, view.Latitude);
        height = view.EyeAltitude;
        heading = view.Heading / 360;
        tilt = view.Tilt / 360;
        resolution = view.GroundResolution();
        zoom = GlobeView.ZoomOf(resolution, view.Latitude);
    }
}
