using System;
using Stride.Core.Mathematics;

namespace VL.Globe;

// The /// text is the tooltip; the reasoning is here.
//
// A geographic camera state (vl-overworld GLOBE-SCOPE-PROPOSAL.md, section 9): the point looked at,
// the height above it, a heading. Never a free 3D pose, so the camera cannot reach the ground by
// construction: Height is clamped to Min/Max Height on every change. Mutable and handed between
// nodes, exactly as VL.Mapsui hands its Map from Drag to ZoomByWheel.
//
// All maths in doubles (a 100 m height is 1.6e-5 radii, near float's resolution at radius 1) and
// converted to Stride floats only for the view matrix. Tilt is phase 2: always 0 (looking straight
// down) until a Tilt node exists.
//
// The two gestures share one primitive, BringUnderCursor: move the camera, heading unchanged, so
// that the point currently under a pixel becomes a wanted point.
// Drag uses it with the point grabbed at press; ZoomByWheel uses it with the point that was under
// the cursor before the height changed. Both invariants ("the grabbed point stays under the
// cursor", "zoom does not move the point under the cursor") are this one rotation, tested once.

/// <summary>Where a globe camera looks from: longitude, latitude, height, heading.</summary>
public sealed class GlobeView
{
    internal GlobeView() { }

    /// <summary>Degrees east of the point straight below the camera.</summary>
    public double Longitude { get; internal set; }

    /// <summary>Degrees north of the point straight below the camera.</summary>
    public double Latitude { get; internal set; }

    /// <summary>Metres above the surface.</summary>
    public double Height { get; internal set; } = 1.5e7;

    /// <summary>Degrees clockwise from north that the top of the view points to.</summary>
    public double Heading { get; internal set; }

    // Tilt (2026-11-21, the user: "想要调整camera的俯仰角度从侧面看你放在地图上的3d模型"). With a tilt the state is
    // MapLibre's: Longitude/Latitude is the point at the CENTRE of the view, Height the distance from
    // the eye to it, Heading and Tilt orient the eye around it - so rotating and tilting turn about
    // the centre, and at Tilt 0 every number means what it meant before (the point straight below, the
    // height above it). EyeAltitude is the height the camera is actually at.
    /// <summary>Degrees the view is tilted from looking straight down: 0 is a map, larger looks toward the horizon.</summary>
    public double Tilt { get; internal set; }

    internal double MaxTilt = 60;   // MapLibre's default maxPitch
    // the tilt limited by the zoom (TiltLimit); off only in tests that study the geometry of any tilt
    internal bool TiltByZoomLimit = true;

    internal double MinHeight = 20, MaxHeight = 4 * GlobeCoordinates.EarthRadius;
    // Terrain (ROADMAP 0.2 step 1.4): the ground's height in metres under the eye and the centre, the higher -
    // written by the Globe drawn with this camera (one frame late, as the view's size). The floor and the near
    // plane are above it, not above the sphere. 0 without terrain.
    internal double Ground;
    // and the ground's height at any longitude and latitude (degrees), metres; null without terrain - for picking
    // on the ground (PickGround), as MapLibre 6.6 picks: a raycast against the DEM on the CPU
    internal Func<double, double, double>? GroundAt;
    // Terrain step 3 (2026-12-13), MapLibre's centerClampedToGround: the point at the centre of the view lies at
    // this height above sea level - on the ground under it at rest (SettleOnGround), held while a gesture or a
    // flight moves the view. Height is the distance from the eye to that point. 0 without terrain.
    internal double CenterElevation;
    // counted up by every gesture and flight on each frame it moves the view: the Globe settles the centre onto
    // the ground only on a frame nothing moved it (MapLibre holds the elevation while a movement runs)
    internal int Moves;
    internal float Radius = 1f;
    internal double FovY = Math.PI / 4;
    internal double Width = 1280, Height_px = 720;
    // The camera's projection scale (M11, M22): projection-space x / M11 is the camera-space slope.
    // Set by GlobeCamera each frame from the projection Stride computed for the window.
    internal double ProjX = 1 / Math.Tan(Math.PI / 8) / (16.0 / 9), ProjY = 1 / Math.Tan(Math.PI / 8);

    internal double HeightScene => Height / GlobeCoordinates.EarthRadius * Radius;
    // the distance from the globe's centre to the view's centre point, scene units
    double CentreRadius => Radius * (1 + CenterElevation / GlobeCoordinates.EarthRadius);
    // a sphere `metres` above sea level, scene units
    double RadiusAt(double metres) => Radius * (1 + metres / GlobeCoordinates.EarthRadius);

    // Height is the distance to the centre point; the floor is on the EYE's altitude, which a tilt
    // lowers to about Height x cos(tilt).
    internal void SetHeight(double metres)
    {
        double floor = Floor();
        Height = Math.Clamp(metres, floor, Math.Max(floor, MaxHeight));
        // zoomed out, the tilt comes down with its limit (Google's maps do the same)
        double limit = TiltLimit();
        if (Tilt > limit) { Tilt = limit; Height = Math.Max(Height, Floor()); }
    }

    // the least Height: the eye at MinHeight above the ground (Ground), a tilt lowering the eye to about Height x cos(tilt)
    // (the centre on the ground: the eye is about CenterElevation + Height x cos(tilt) up)
    internal double Floor() => Math.Max(MinHeight, MinHeight + Math.Max(0, Ground) - CenterElevation) / Math.Max(Math.Cos(Tilt * Math.PI / 180), 0.2);

    // ROADMAP 4f step 1 (2026-11-22): the tilt allowed grows with the zoom, as Google's vector maps
    // allow it - 30 degrees to z10, 45 at z14, 60 at z15, 67.5 from z15.5, linear between - so a tilted
    // view far out does not reach the coarse tiles of the distance (no buildings below z13). MaxTilt
    // stays the ceiling. The zoom is the 256-px zoom at the centre of the view, as GlobeViewInfo's.
    static readonly (double zoom, double tilt)[] TiltByZoom = { (10, 30), (14, 45), (15, 60), (15.5, 67.5) };

    /// <summary>The most this view may be tilted at its present zoom: MaxTilt or less.</summary>
    internal double TiltLimit() => TiltByZoomLimit ? Math.Min(MaxTilt, TiltAllowedAt(ZoomOf(GroundResolution(), Latitude))) : MaxTilt;

    internal static double TiltAllowedAt(double zoom)
    {
        if (zoom <= TiltByZoom[0].zoom) return TiltByZoom[0].tilt;
        for (int i = 1; i < TiltByZoom.Length; i++)
            if (zoom <= TiltByZoom[i].zoom)
            {
                var (z0, t0) = TiltByZoom[i - 1]; var (z1, t1) = TiltByZoom[i];
                return t0 + (t1 - t0) * (zoom - z0) / (z1 - z0);
            }
        return TiltByZoom[^1].tilt;
    }

    // Ground resolution and web-map zoom (ROADMAP 0.1 item 2): GeoLibre's camera sync
    // (cesium-camera.ts groundResolution) - a 256-px tile at zoom z spans cos(lat) x 2 pi R / 2^z metres
    // of ground, so a zoom IS a resolution at a latitude, and VL.Mapsui shows the same ground at the same
    // zoom. Measured at the centre of the view, along the line of sight (tilt included).
    internal const double MetresPerPixelAtZoom0 = 2 * Math.PI * GlobeCoordinates.EarthRadius / 256;   // 156543.03

    /// <summary>Ground metres one pixel covers at the centre of the view; Height_px is the window's height.</summary>
    internal double GroundResolution() => Height * 2 * Math.Tan(FovY / 2) / Math.Max(1, Height_px);

    /// <summary>The web-map zoom whose 256-px tiles have this ground resolution at this latitude.</summary>
    internal static double ZoomOf(double metresPerPixel, double latitude)
        => Math.Log2(MetresPerPixelAtZoom0 * Math.Cos(latitude * Math.PI / 180) / Math.Max(metresPerPixel, 1e-9));

    /// <summary>The eye's height above the surface, in metres.</summary>
    internal double EyeAltitude => (Pose().eye.Length / Radius - 1) * GlobeCoordinates.EarthRadius;

    /// <summary>Turn the view about the point at its centre: heading by <paramref name="degreesHeading"/>, tilt by <paramref name="degreesTilt"/>, tilt kept within 0..TiltLimit.</summary>
    internal void RotateBy(double degreesHeading, double degreesTilt)
    {
        Heading = ((Heading + degreesHeading) % 360 + 540) % 360 - 180;
        Tilt = Math.Clamp(Tilt + degreesTilt, 0, TiltLimit());
        SetHeight(Height);   // the floor moved with the tilt
        Moves++;
    }

    /// <summary>The ground's height under the view's centre, metres; 0 without terrain.</summary>
    internal double GroundUnderCentre() => GroundAt?.Invoke(Longitude, Latitude) ?? 0;

    // MapLibre's centre clamped to the ground, at rest (its Transform.recalculateZoomAndCenter): the centre point
    // moves along the sight line through the middle of the screen onto the ground there - the eye and the direction
    // it looks stay exactly where they are, so nothing on the screen moves, and the view then turns, tilts and zooms
    // about the ground the user sees instead of about sea level under it. Without terrain the same puts it back on
    // the sphere. False when nothing changed.
    internal bool SettleOnGround()
    {
        if (GroundAt is null && CenterElevation == 0) return false;
        if (PickGround(new D3(0, 0, 1)) is not { } hit) return false;   // the eye under the ground: the floor's work
        var t = hit.Direction;
        var was = Unit(Longitude, Latitude);
        if (Math.Abs(hit.Height - CenterElevation) < 1e-3 && (t - was).Length < 1e-10) return false;
        var (eye, fwd, up) = Pose();
        var centre = t * RadiusAt(hit.Height);
        double height = (centre - eye).Length / Radius * GlobeCoordinates.EarthRadius;
        // the same forward and up about the new centre: eye, old centre and new centre lie in the plane of forward
        // and up, so tilt and heading say the same direction about it
        double tilt = Math.Acos(Math.Clamp(-D3.Dot(fwd, t), -1, 1)) * 180 / Math.PI;
        var level = up - t * D3.Dot(up, t);
        if (level.Length > 1e-12)
        {
            var (east, north) = Frame(t);
            Heading = Math.Atan2(D3.Dot(level, east), D3.Dot(level, north)) * 180 / Math.PI;
        }
        Longitude = Math.Atan2(t.X, t.Z) * 180 / Math.PI;
        Latitude = Math.Asin(Math.Clamp(t.Y, -1, 1)) * 180 / Math.PI;
        CenterElevation = hit.Height;
        Height = height;
        Tilt = tilt;
        return true;
    }

    // ---------------------------------------------------------------- frame and pose

    internal static D3 Unit(double lonDeg, double latDeg)
    {
        double lon = lonDeg * Math.PI / 180, lat = latDeg * Math.PI / 180, c = Math.Cos(lat);
        return new D3(c * Math.Sin(lon), Math.Sin(lat), c * Math.Cos(lon));
    }

    /// <summary>East and north at a unit surface point (Stride Sphere axes: y north).</summary>
    internal static (D3 east, D3 north) Frame(D3 up)
    {
        var east = D3.Cross(new D3(0, 1, 0), up);
        if (east.Length < 1e-9) east = new D3(1, 0, 0);      // at a pole any east will do
        east = east.Normalized;
        return (east, D3.Cross(up, east).Normalized);
    }

    /// <summary>Eye, forward (unit), up (unit, the top of the screen), in scene units.</summary>
    internal (D3 eye, D3 forward, D3 up) Pose()
    {
        var t = Unit(Longitude, Latitude);
        var dir = Ahead(t);
        double p = Tilt * Math.PI / 180;
        var fwd = -t * Math.Cos(p) + dir * Math.Sin(p);   // tilt 0: straight down
        var up = dir * Math.Cos(p) + t * Math.Sin(p);     // tilt 0: the heading direction
        return (t * CentreRadius - fwd * HeightScene, fwd, up);
    }

    /// <summary>The horizontal direction the heading points to at a unit surface point.</summary>
    D3 Ahead(D3 t)
    {
        var (east, north) = Frame(t);
        double hd = Heading * Math.PI / 180;
        return north * Math.Cos(hd) + east * Math.Sin(hd);
    }

    internal Matrix ViewMatrix()
    {
        var (eye, fwd, up) = Pose();
        return Matrix.LookAtRH(eye.ToVector3(), (eye + fwd).ToVector3(), up.ToVector3());
    }

    // Camera-relative rendering (ROADMAP item 1): the view with the eye at the origin - rotation only,
    // no large numbers. Everything drawn with it must be placed at (its position - eye), the
    // subtraction done in double; GlobeCamera hands that eye to Globe through GlobeCameraFrame.
    /// <summary>The view matrix of a camera at the origin with this pose's orientation.</summary>
    internal static Matrix ViewRotation(D3 forward, D3 up)
        => Matrix.LookAtRH(Vector3.Zero, forward.ToVector3(), up.ToVector3());

    /// <summary>Near and far planes that follow the height: near a tenth of the way down, far past the horizon.</summary>
    internal (float near, float far) ClipPlanes()
    {
        // the eye's altitude above the ground: a tilt brings the ground nearer than Height, a mountain under the eye nearer still
        var h = Math.Max(Pose().eye.Length - Radius - Math.Max(0, Ground) / GlobeCoordinates.EarthRadius * Radius, 1e-12);
        var horizon = Math.Sqrt((Radius + h) * (Radius + h) - Radius * (double)Radius);
        return ((float)Math.Max(h * 0.1, 1e-9), (float)(horizon * 1.1 + Radius * 0.01));
    }

    // ---------------------------------------------------------------- picking

    /// <summary>The world-space ray through a pixel (origin top-left).</summary>
    internal (D3 origin, D3 dir) Ray(double x, double y)
    {
        var (eye, fwd, up) = Pose();
        var right = D3.Cross(fwd, up).Normalized;
        double t = Math.Tan(FovY / 2), aspect = Width / Math.Max(1, Height_px);
        double nx = 2 * x / Math.Max(1, Width) - 1, ny = 1 - 2 * y / Math.Max(1, Height_px);
        return (eye, (fwd + right * (nx * t * aspect) + up * (ny * t)).Normalized);
    }

    // A cursor is kept in CAMERA space (right, up, forward components of its ray), because that is
    // what stays fixed under the cursor while the rig rotates: re-picking the same camera-space
    // direction after a rotation is "the same pixel". vvvv's Mouse [Stride.Input] gives a world ray;
    // CameraDirection turns it into this form against the current pose.

    /// <summary>A world ray direction as (right, up, forward) components of the current pose.</summary>
    internal D3 CameraDirection(D3 worldDir)
    {
        var (_, fwd, up) = Pose();
        var right = D3.Cross(fwd, up).Normalized;
        var d = worldDir.Normalized;
        return new D3(D3.Dot(d, right), D3.Dot(d, up), D3.Dot(d, fwd));
    }

    internal D3 CameraDirection(double x, double y) => CameraDirection(Ray(x, y).dir);

    // The cursor as vvvv's Mouse gives it in projection space (-1..1, y up), turned into a camera-space
    // direction in doubles. The Mouse node's world Ray was unprojected in float from near/far points
    // close to an eye of magnitude ~1: 100 m above the ground the near plane is 10 m away and float
    // spacing at 1.0 is ~0.4 m, so the ray direction carried a few percent of noise - metres on the
    // ground, tens of pixels, a violent jitter when dragging low (the user, 2026-11-09). Projection
    // space has no such cancellation.
    /// <summary>A camera-space direction from a projection-space cursor position.</summary>
    internal D3 CameraDirectionFromProjection(double px, double py) => new D3(px / ProjX, py / ProjY, 1).Normalized;

    /// <summary>The unit surface point along a camera-space direction, or null when it misses the globe.</summary>
    /// <param name="horizon">When it misses: the point of the horizon nearest the direction instead (drags only).</param>
    /// <summary>Where a camera-space direction meets the ground - the terrain when there is one, else the sphere: the unit direction there and the ground's height, metres.</summary>
    // MapLibre's raycastTerrain (6.6): along the ray from the eye, stepping by a fraction of the height left above the
    // ground (never less than a metre), until below it; then halved twenty times. Past the sphere's far side: none.
    internal (D3 Direction, double Height)? PickGround(D3 camDir)
    {
        if (GroundAt is not { } groundAt) return PickDir(camDir) is { } onSphere ? (onSphere, 0) : null;
        var (o, fwd, up) = Pose();
        var right = D3.Cross(fwd, up).Normalized;
        var d = (right * camDir.X + up * camDir.Y + fwd * camDir.Z).Normalized;
        double unit = GlobeCoordinates.EarthRadius / Radius;   // metres a scene unit
        double Above(double s, out D3 at)
        {
            at = o + d * s;
            var n = at.Normalized;
            double lon = Math.Atan2(n.X, n.Z) * 180 / Math.PI, lat = Math.Asin(Math.Clamp(n.Y, -1, 1)) * 180 / Math.PI;
            return (at.Length - Radius) * unit - groundAt(lon, lat);
        }
        // the sphere's far end of the ray, or where it leaves the sphere's top (10 km) after passing over it
        double b = D3.Dot(o, d), c = D3.Dot(o, o) - Radius * (double)Radius;
        double disc = b * b - c;
        double end = disc >= 0 ? -b - Math.Sqrt(disc) : -b + Math.Sqrt(Math.Max(0, b * b - D3.Dot(o, o) + Math.Pow(Radius * (1 + 10000 / GlobeCoordinates.EarthRadius), 2)));
        if (!(end > 0)) return null;
        double s0 = 0, h0 = Above(0, out _);
        if (h0 <= 0) return null;   // the eye under the ground
        for (int i = 0; i < 2000 && s0 < end; i++)
        {
            double step = Math.Max(h0 * 0.25 / unit, 1 / unit);
            double s1 = Math.Min(s0 + step, end), h1 = Above(s1, out _);
            if (h1 <= 0)
            {
                for (int k = 0; k < 20; k++)
                {
                    double m = (s0 + s1) / 2;
                    if (Above(m, out _) > 0) s0 = m; else s1 = m;
                }
                Above(s1, out var at);
                var dir = at.Normalized;
                double lon = Math.Atan2(dir.X, dir.Z) * 180 / Math.PI, lat = Math.Asin(Math.Clamp(dir.Y, -1, 1)) * 180 / Math.PI;
                return (dir, groundAt(lon, lat));
            }
            s0 = s1; h0 = h1;
        }
        return null;
    }

    // surface: metres above sea level of the sphere picked on - a drag or a zoom holds the place it grabbed at the
    // height of the ground there (MapLibre drags on the grabbed point's elevation)
    internal D3? PickDir(D3 camDir, bool horizon = false, double surface = 0)
    {
        var (o, fwd, up) = Pose();
        var right = D3.Cross(fwd, up).Normalized;
        var d = (right * camDir.X + up * camDir.Y + fwd * camDir.Z).Normalized;
        double r = RadiusAt(surface);
        double b = D3.Dot(o, d), c = D3.Dot(o, o) - r * r;
        double disc = b * b - c;
        if (disc >= 0)
        {
            double s = -b - Math.Sqrt(disc);
            if (s > 0) return (o + d * s).Normalized;
        }
        return horizon ? HorizonToward(o, d, r) : null;
    }

    // MapLibre's globe drag past the edge (the user's choice, 2026-11-23; before, the camera stopped as
    // the cursor left the globe): the cursor in space holds the point of the horizon nearest its
    // direction. Seen from the eye o the horizon is a cone round the direction to the centre, of
    // half-angle a with sin a = R / |o|; the direction is turned toward the centre, in the plane of the
    // two, onto the cone, and the point where that sight line touches the sphere is the one.
    D3? HorizonToward(D3 o, D3 d, double r)
    {
        double dist = o.Length;
        if (dist <= r) return null;
        var toCentre = o * (-1 / dist);
        double cosA = Math.Sqrt(dist * dist - r * r) / dist, sinA = r / dist;
        // d's part across the centre's direction: which way round the cone to go
        var across = d - toCentre * D3.Dot(d, toCentre);
        if (across.Length < 1e-15) return null;   // looking straight at the centre cannot miss
        across = across * (1 / across.Length);
        var tangent = toCentre * cosA + across * sinA;
        return (o + tangent * Math.Sqrt(dist * dist - r * r)).Normalized;
    }

    // ---------------------------------------------------------------- the one primitive

    /// <summary>The unit surface point under a pixel, or null when the pixel is off the globe.</summary>
    internal D3? Pick(double x, double y) => PickDir(CameraDirection(x, y));

    // North stays up (the user, 2026-11-20: "拖动一下就是会拖歪掉，歪了也很难摆正"). The rigid rotation
    // about now x wanted is the shortest move, but along a curved path those rotations add up to a
    // turn of the heading - 31 degrees for one circle dragged at globe scale, 50 for ten wheel notches
    // toward a corner (GlobeViewFacts) - and no gesture turns it back. Cesium constrains its globe
    // rotation to the polar axis by default and MapLibre's globe pans without touching the bearing,
    // so: the rigid rotation only as a first guess, then Heading restored and Longitude/Latitude
    // refined by Gauss-Newton until the wanted point is under the cursor again.
    /// <summary>Move the camera, keeping its heading, so that the point now along <paramref name="camDir"/> becomes <paramref name="wanted"/>.</summary>
    /// <returns>False when the direction misses the globe; the view is then unchanged.</returns>
    //
    // From where the camera is first: one frame's move is small, so Newton converges there and never
    // crosses a pole. The rigid rotation is only the fallback guess for a move too large for that - it
    // used to be the first guess, and dragging the pole into view (the camera's latitude at its 89.9
    // limit) put that guess over the pole, 180 degrees of longitude away; each frame then jumped
    // between the two sides and the globe shook (the user, 2026-11-21, "仿佛转不过来一样").
    // Of two exact answers the one on this side of the pole is kept: over it the same point is under
    // the cursor again with the camera 180 degrees round, which is the jump this replaced. A large
    // move's first Newton step can also overshoot the limit when the answer lies well inside it, so
    // "at the pole" is believed only when the rigid guess finds nothing nearer.
    internal bool BringUnderCursor(D3 wanted, D3 camDir, bool horizon = false, double surface = 0)
    {
        double lon0 = Longitude, lat0 = Latitude, heading = Heading;
        var near = Refine(wanted, camDir, horizon, surface);
        if (near == Fit.Exact) return true;
        double lonNear = Longitude, latNear = Latitude;

        Longitude = lon0; Latitude = lat0;
        bool rig = RotateRig(wanted, camDir, horizon, surface);
        Heading = heading;
        if (rig)
        {
            Latitude = Math.Clamp(Latitude, -MaxLatitude, MaxLatitude);
            if (Refine(wanted, camDir, horizon, surface) == Fit.Exact && Math.Abs(Wrap(Longitude - lon0)) < 90) return true;
        }
        if (near == Fit.AtPole) { Longitude = lonNear; Latitude = latNear; return true; }
        Longitude = lon0; Latitude = lat0;
        return false;

        static double Wrap(double deg) => deg - 360 * Math.Round(deg / 360);
    }

    // MapLibre's MAX_VALID_LATITUDE: the centre never goes nearer a pole (was 89.9; near it the solve
    // has no good answer - the user, 2026-11-23, "甚至会闪动到北极去")
    const double MaxLatitude = 85.051129;

    enum Fit { Exact, AtPole, Failed }

    /// <summary>Newton steps on (Longitude, Latitude) with the heading fixed.</summary>
    // Exact: the point is under the cursor. AtPole: the latitude reached its limit before that, and only
    // the longitude was fitted - the cross-screen part; the grabbed point then stays below the cursor
    // and the camera stops, as a map stops at its edge. Failed: the cursor left the globe, or no
    // convergence from here.
    Fit Refine(D3 wanted, D3 camDir, bool horizon = false, double surface = 0)
    {
        var (east, north) = Frame(wanted);
        (double, double)? Residual()
        {
            if (PickDir(camDir, horizon, surface) is not { } p) return null;
            var r = p - wanted;
            return (D3.Dot(r, east), D3.Dot(r, north));
        }
        // A step of 1e-7 degrees is 1.1 cm on the ground: small against any frame's move, large
        // against double's 1e-16 - the difference quotient keeps ~9 digits, and the residual itself
        // is computed exactly, so the iteration converges to the true point regardless.
        const double d = 1e-7;
        const double close = 1e-28;   // squared, 1e-14 radii: 0.06 mm
        bool atPole = false;
        for (int it = 0; it < 12; it++)
        {
            if (Residual() is not var (rx, ry)) return Fit.Failed;
            if (atPole ? rx * rx < close : rx * rx + ry * ry < close) return atPole ? Fit.AtPole : Fit.Exact;
            double lon = Longitude, lat = Latitude;
            Longitude = lon + d; var ex = Residual(); Longitude = lon;
            if (ex is not var (ax, ay)) return Fit.Failed;
            double j11 = (ax - rx) / d, j21 = (ay - ry) / d;
            if (!atPole)
            {
                Latitude = lat + d; var ey = Residual(); Latitude = lat;
                if (ey is not var (bx, by)) return Fit.Failed;
                double j12 = (bx - rx) / d, j22 = (by - ry) / d;
                double det = j11 * j22 - j12 * j21;
                if (Math.Abs(det) < 1e-30) return Fit.Failed;
                double nextLat = lat - (-j21 * rx + j11 * ry) / det;
                if (Math.Abs(nextLat) <= MaxLatitude)
                {
                    Longitude = lon - (j22 * rx - j12 * ry) / det;
                    Latitude = nextLat;
                    continue;
                }
                // the point would need the camera past the pole: stop there, fit the rest across
                atPole = true;
                Latitude = Math.Clamp(nextLat, -MaxLatitude, MaxLatitude);
                continue;
            }
            if (Math.Abs(j11) < 1e-30) return Fit.AtPole;
            Longitude = lon - rx / j11;
        }
        if (Residual() is not var (fx, fy)) return Fit.Failed;
        if (atPole) return fx * fx < 1e-20 ? Fit.AtPole : Fit.Failed;
        return fx * fx + fy * fy < 1e-20 ? Fit.Exact : Fit.Failed;
    }

    /// <summary>The shortest move: rotate the whole rig about the centre by the rotation taking the point under the cursor to the wanted one.</summary>
    bool RotateRig(D3 wanted, D3 camDir, bool horizon = false, double surface = 0)
    {
        if (PickDir(camDir, horizon, surface) is not { } now) return false;
        var axis = D3.Cross(now, wanted);
        double sin = axis.Length, cos = Math.Clamp(D3.Dot(now, wanted), -1, 1);
        if (sin < 1e-15) return true;                          // already there
        axis = axis * (1 / sin);
        double angle = Math.Atan2(sin, cos);

        // the centre point and the heading direction travel with the rotation (at tilt 0 these are
        // -forward and up, the rig's own axes, as before)
        var t0 = Unit(Longitude, Latitude);
        var t = Rotate(t0, axis, angle);
        var top = Rotate(Ahead(t0), axis, angle);
        Latitude = Math.Asin(Math.Clamp(t.Y, -1, 1)) * 180 / Math.PI;
        Longitude = Math.Atan2(t.X, t.Z) * 180 / Math.PI;
        var (east, north) = Frame(t);
        Heading = Math.Atan2(D3.Dot(top, east), D3.Dot(top, north)) * 180 / Math.PI;
        return true;
    }

    static D3 Rotate(D3 v, D3 k, double a)   // Rodrigues
        => v * Math.Cos(a) + D3.Cross(k, v) * Math.Sin(a) + k * (D3.Dot(k, v) * (1 - Math.Cos(a)));

    // ---------------------------------------------------------------- gestures

    // ---------------------------------------------------------------- the drag, as MapLibre GL JS drags a globe

    // GL JS (v5, vertical_perspective_camera_helper.handleMapControlsPan): "We avoid using the 'grab a
    // place and move it around' approach from mercator here, since it is not a very pleasant way to pan
    // a globe." Grabbing near a pole, with north kept up, has no answer once the point would need the
    // camera past the pole; our solve then took the other side's - 125-180 degrees in a frame, the
    // view flashing to the pole (the user, 2026-11-23; PoleDragFacts). So, as GL JS: while the globe
    // is drawn as a globe (its style's default turns to Mercator between MapLibre zoom 10 and 12, and
    // its controls are the globe's below 12) the cursor's move in pixels moves the centre by the
    // centre's degrees per pixel (computeGlobePanCenter), latitude held within MaxLatitude; above it
    // the grab, exact, as GL JS's Mercator controls. Chosen at the press: one drag, one rule.

    /// <summary>MapLibre's zoom below which GL JS's globe controls are used.</summary>
    internal const double GlobeControlsBelowZoom = 12;

    internal sealed class DragSession
    {
        readonly D3? _grabbed;
        readonly double _surface;   // the grabbed place's height above sea level, metres
        readonly bool _globe;
        double _x, _y;

        /// <summary>A drag pressed at pixel (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="view"/>, the camera direction there <paramref name="camDir"/>.</summary>
        public DragSession(GlobeView view, double x, double y, D3 camDir)
        {
            _x = x; _y = y;
            _globe = ZoomOf(view.GroundResolution(), view.Latitude) - 1 < GlobeControlsBelowZoom;
            if (_globe) return;
            // on the ground the Terrain input draws, held at its height; pressed in space, the horizon's point
            if (view.PickGround(camDir) is { } hit) { _grabbed = hit.Direction; _surface = hit.Height; }
            else _grabbed = view.PickDir(camDir, horizon: true);
        }
        public DragSession(GlobeView view, double x, double y) : this(view, x, y, view.CameraDirection(x, y)) { }

        public bool GlobeControls => _globe;

        /// <summary>The cursor is now at pixel (x, y), camera direction <paramref name="camDir"/>.</summary>
        public void Move(GlobeView view, double x, double y, D3 camDir)
        {
            if (_globe) view.PanBy(x - _x, y - _y);
            else if (_grabbed is { } g) view.BringUnderCursor(g, camDir, horizon: true, _surface);
            view.Moves++;
            _x = x; _y = y;
        }
        public void Move(GlobeView view, double x, double y) => Move(view, x, y, view.CameraDirection(x, y));
    }

    /// <summary>GL JS's computeGlobePanCenter: the cursor moved by (dx, dy) pixels (y down); the map follows it.</summary>
    internal void PanBy(double dx, double dy)
    {
        if (dx == 0 && dy == 0) return;
        // the move turned by the bearing (GL JS's Point.rotate)
        double b = Heading * Math.PI / 180;
        double rx = dx * Math.Cos(b) - dy * Math.Sin(b), ry = dx * Math.Sin(b) + dy * Math.Cos(b);
        // degrees of arc per pixel at the centre (GL JS's getDegreesPerPixel), and the zoom the globe
        // would have at the equator at this size (its normalizedGlobeZoom), in MapLibre's 512-px zoom
        double degreesPerPixel = GroundResolution() / GlobeCoordinates.EarthRadius * 180 / Math.PI;
        double normalizedZoom = Math.Log2(360 / degreesPerPixel / 512);
        static double Sec(double degrees) => 1 / Math.Cos(degrees * Math.PI / 180);
        double far = Math.Clamp((normalizedZoom - 7) / (3 - 7), 0, 1);   // remapSaturate(z, 7, 3, 0, 1)
        double lngSpeed = Sec(Latitude) + (Sec(Math.Min(Math.Abs(Latitude), 60)) - Sec(Latitude)) * far;
        double lon = Longitude - rx * degreesPerPixel * lngSpeed;
        Longitude = ((lon + 180) % 360 + 360) % 360 - 180;
        Latitude = Math.Clamp(Latitude + ry * degreesPerPixel, -MaxLatitude, MaxLatitude);
    }

    /// <summary>One frame of a drag: the grabbed point is brought back under the cursor.</summary>
    internal void DragTo(D3 grabbed, D3 camDir) => BringUnderCursor(grabbed, camDir, horizon: true);
    internal void DragTo(D3 grabbed, double x, double y) => DragTo(grabbed, CameraDirection(x, y));

    /// <summary>Multiply the height by <paramref name="factor"/> keeping the point under the cursor where it is.</summary>
    internal void ZoomAt(D3 camDir, double factor)
    {
        var before = PickGround(camDir);
        SetHeight(Height * factor);
        if (before is { } p) BringUnderCursor(p.Direction, camDir, surface: p.Height);
        Moves++;
    }
    internal void ZoomAt(double x, double y, double factor) => ZoomAt(CameraDirection(x, y), factor);

    // The view as MapLibre's URL hash, #zoom/lat/lng/bearing/pitch (maplibre-gl-js src/ui/hash.ts):
    // the user can name the view they saw a fault in (the camera nodes log it after every gesture),
    // a test can load it, and the same text in a MapLibre page shows GL JS's picture of that place.
    // MapLibre's zoom is in 512-px tiles, one below ours; its bearing is our heading, its pitch our tilt.
    /// <summary>The view as MapLibre writes it in a page's address: #zoom/latitude/longitude/bearing/pitch.</summary>
    internal string Hash()
    {
        double zoom = ZoomOf(GroundResolution(), Latitude) - 1;
        return FormattableString.Invariant($"#{zoom:F2}/{Latitude:F5}/{Longitude:F5}/{Heading:F1}/{Tilt:F1}");
    }

    /// <summary>Moves the view to a MapLibre hash (#zoom/lat/lng[/bearing[/pitch]]); false if it is not one.</summary>
    internal bool TryApplyHash(string hash)
    {
        var parts = (hash ?? "").Trim().TrimStart('#').Split('/');
        if (parts.Length < 3) return false;
        var n = new double[5];
        for (int i = 0; i < parts.Length && i < 5; i++)
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n[i])) return false;
        Latitude = Math.Clamp(n[1], -85.0511, 85.0511);
        Longitude = ((n[2] + 180) % 360 + 360) % 360 - 180;
        CenterElevation = GroundUnderCentre();
        Heading = ((n[3] % 360) + 540) % 360 - 180;
        Tilt = Math.Clamp(n[4], 0, MaxTilt);
        // the height whose ground resolution at the centre is that of MapLibre's zoom (ours is one more)
        double metresPerPixel = MetresPerPixelAtZoom0 * Math.Cos(Latitude * Math.PI / 180) / Math.Pow(2, n[0] + 1);
        SetHeight(metresPerPixel * Math.Max(1, Height_px) / (2 * Math.Tan(FovY / 2)));
        return true;
    }

    public override string ToString() => $"{Longitude:F4}, {Latitude:F4} at {Height:F0} m";
}

/// <summary>A double-precision 3-vector, internal to the camera maths.</summary>
internal readonly record struct D3(double X, double Y, double Z)
{
    public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static D3 operator -(D3 a, D3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static D3 operator -(D3 a) => new(-a.X, -a.Y, -a.Z);
    public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(D3 a, D3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static D3 Cross(D3 a, D3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Length => Math.Sqrt(Dot(this, this));
    public D3 Normalized => this * (1 / Length);
    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);

    // Written out by hand. The compiler's record ToString prints every public property, and
    // Normalized is a D3: printing it printed its Normalized, and so on - a StackOverflowException,
    // uncatchable, that closed vvvv the first time Drag logged a grabbed point (NOTES.md 2026-11-09).
    public override string ToString() => FormattableString.Invariant($"({X}, {Y}, {Z})");
}
