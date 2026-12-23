using System;
using Stride.Core.Mathematics;
using Microsoft.Extensions.Logging;
using Stride.Engine;
using Stride.Input;   // IsButtonDown is an extension there
using VL.Core;
using VL.Core.Import;

namespace VL.Globe;

// The /// text is the tooltip. The reasoning lives here and in GlobeView.cs.
//
// Three nodes mirroring VL.Mapsui's Map + Drag + ZoomByWheel (vl-overworld GLOBE-SCOPE-PROPOSAL.md,
// section 9): GlobeCamera holds the state and turns it into a Stride camera; Drag and ZoomByWheel
// change it. The mouse is the patch's: they take the world Ray that vvvv's own Mouse [Stride.Input]
// node gives for the camera it is wired to, so nothing reads input behind the reader's back - the
// rule VL.Mapsui settled on, and the way Stride patches already speak about the cursor.
//
// The state lags the picture by at most one frame (Drag changes the view after the Mouse node
// computed its ray from last frame's camera); the ray is converted to camera space against the pose
// it was computed from, so the lag never shows as drift.

/// <summary>A camera that moves like a map: drag to move, the wheel to zoom, right drag to turn and tilt.</summary>
/// <remarks>
/// For GlobeWindow's Camera, or SceneWindow's Camera and the scene with Globe. It reads the mouse of the window it is shown in, as OrbitCamera does.
/// Reset goes back to the Initial values.
/// </remarks>
// DESIGN-NODES step 2 (the user's decision, 2026-11-23): shaped as Stride's OrbitCamera - Initial pins, the
// mouse read by the camera itself (a CameraInputSourceComponent on its entity, which the window rendering
// it fills, as OrbitCamera's patch does), Reset, Enabled last. Drag, ZoomByWheel and DragRotate stay as
// nodes for patches that want their own gestures (Mouse off), and are what this camera runs inside.
[ProcessNode(Name = "GlobeCamera", Category = "Globe")]
public sealed class GlobeCameraNode : IDisposable
{
    readonly GlobeView _view = new();
    readonly Entity _entity = new("GlobeCamera");
    readonly CameraComponent _camera = new() { UseCustomViewMatrix = true, UseCustomAspectRatio = false };
    readonly Engine.Camera.GlobeCameraFrame _frame = new();
    readonly VL.Stride.Input.CameraInputSourceComponent _input = new();
    readonly VL.Lib.Basics.Resources.IResourceHandle<global::Stride.Input.InputManager> _inputManager;
    readonly GlobeDragNode _drag;
    readonly GlobeZoomByWheelNode _wheel;
    readonly GlobeDragRotateNode _rotate;
    bool _initialised, _wasReset;
    readonly ILogger _logger;
    // ROADMAP 4g: GL JS's bench motion, only when vvvv was started with VLGLOBE_BENCH=pan
    readonly Engine.Diagnostics.CameraBench? _bench = Engine.Diagnostics.CameraBench.FromEnvironment();

    public GlobeCameraNode(NodeContext nodeContext)
    {
        _logger = nodeContext.GetLogger();
        _entity.Add(_camera);
        _entity.Add(_frame);
        _entity.Add(_input);
        _frame.View = _view;
        _inputManager = VL.Stride.Resources.GetInputManagerHandle(VL.Core.AppHost.Current.Services);
        _drag = new GlobeDragNode(nodeContext);
        _wheel = new GlobeZoomByWheelNode(nodeContext);
        _rotate = new GlobeDragRotateNode(nodeContext);
    }

    public void Dispose() => _inputManager.Dispose();

    /// <param name="initialCenter">Longitude (X) and latitude (Y) to look at, on open and on Reset. Unconnected: 0 E, 20 N.</param>
    /// <param name="initialHeight">Metres above the surface, on open and on Reset.</param>
    /// <param name="initialHeading">Where the top of the view points, in cycles clockwise from north (0.25 = east), on open and on Reset.</param>
    /// <param name="initialTilt">How far from looking straight down, in cycles (0.125 = 45 degrees), on open and on Reset.</param>
    /// <param name="minHeight">The camera never comes lower, in metres.</param>
    /// <param name="maxHeight">The camera never goes higher, in metres.</param>
    /// <param name="verticalFieldOfView">In cycles, as OrbitCamera's: 0.125 = 45 degrees.</param>
    /// <param name="maxTilt">The most the view can be tilted, in cycles (at most 85 degrees).</param>
    /// <param name="radius">The globe's radius in scene units - the same as Globe's.</param>
    /// <param name="mouse">Moves with the mouse of the window it is shown in. Off: only Drag, ZoomByWheel and the navigation nodes move it.</param>
    /// <param name="screenHeight">The height of the view in pixels; 0 takes it from the window it is shown in.</param>
    /// <param name="reset">Goes back to the Initial values.</param>
    /// <param name="enabled">Off: the mouse does not move it.</param>
    /// <param name="view">The camera's state, for the navigation nodes, ScreenToGlobe and GlobeViewInfo.</param>
    // Node round 2 (2026-12-17, docs/DESIGN-NODES-2.md): the place one Coordinate (VL.Mapsui's Initial Center),
    // the angles in cycles as vvvv's own - OrbitCamera's Initial Vertical Field Of View is 0.14.
    [return: Pin(Name = "Output")]
    public Entity Update(
        out GlobeView view,
        NetTopologySuite.Geometries.Coordinate? initialCenter = null, double initialHeight = 1.5e7, double initialHeading = 0, double initialTilt = 0,
        double minHeight = 20, double maxHeight = 2.5e7, float verticalFieldOfView = 0.125f, double maxTilt = 60.0 / 360, float radius = 1f,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] bool mouse = true,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] float screenHeight = 0f,
        bool reset = false, bool enabled = true)
    {
        _view.MinHeight = Math.Max(1, minHeight);
        _view.MaxHeight = Math.Max(_view.MinHeight, maxHeight);
        _view.Radius = radius > 0 ? radius : 1f;
        _view.FovY = MathUtil.DegreesToRadians(Math.Clamp(verticalFieldOfView * 360f, 1f, 170f));
        _view.MaxTilt = Math.Clamp(maxTilt * 360, 0, 85);

        // the window this camera is shown in: its mouse, and its size (Stride's SplitMouseDevice reads them so)
        var device = _input.InputSource is { } source ? FirstMouse(source) : null;
        float height = screenHeight > 0 ? screenHeight : device is { SurfaceSize.Y: > 0 } d ? d.SurfaceSize.Y : 1080f;
        _view.Height_px = Math.Max(1, height);   // for GlobeViewInfo's resolution and zoom
        if (_view.Tilt > _view.MaxTilt) _view.RotateBy(0, 0);   // a lowered limit applies at once

        bool resetNow = reset && !_wasReset;
        _wasReset = reset;
        if (!_initialised || resetNow)
        {
            _view.Longitude = initialCenter?.X ?? 0;
            _view.Latitude = Math.Clamp(initialCenter?.Y ?? 20, -89.9, 89.9);
            _view.CenterElevation = _view.GroundUnderCentre();
            _view.Heading = Engine.Camera.Navigation.WrapHeading(initialHeading * 360);
            _view.Tilt = Math.Clamp(initialTilt * 360, 0, _view.MaxTilt);
            _initialised = true;
            _view.SetHeight(initialHeight);
            if (resetNow) GlobeViewLog.Write(_logger, _view);
        }
        else _view.SetHeight(_view.Height);   // a changed Min/Max applies at once
        _bench?.Step(_view, _logger);

        if (enabled && mouse && device is not null)
        {
            // projection space, y up, as Mouse [Stride.Input]'s Position in Projection
            var p = device.Position;
            var position = new Vector2(p.X * 2 - 1, 1 - p.Y * 2);
            float wheel = 0;
            foreach (var e in _inputManager.Resource.Events)
                if (e is global::Stride.Input.MouseWheelEvent w && ReferenceEquals(w.Device, device)) wheel += w.WheelDelta;
            _drag.Update(_view, position, device.IsButtonDown(global::Stride.Input.MouseButton.Left));
            _wheel.Update(_view, position, wheel);
            _rotate.Update(_view, position, device.IsButtonDown(global::Stride.Input.MouseButton.Right));
        }

        // Camera-relative (ROADMAP item 1): the eye stays in double in the frame component, the view
        // is rotation only. An absolute view put the eye at ~1.0 in float - a 0.4 m lattice.
        var (eye, fwd, up) = _view.Pose();
        _frame.Eye = eye;
        _camera.ViewMatrix = GlobeView.ViewRotation(fwd, up);
        // Stride computes the projection for the window's aspect each frame; keep its scale for the
        // gestures (one frame old, which is the frame the cursor was seen in).
        var proj = _camera.ProjectionMatrix;
        if (proj.M11 > 0 && proj.M22 > 0) { _view.ProjX = proj.M11; _view.ProjY = proj.M22; }
        var (near, far) = _view.ClipPlanes();
        _camera.NearClipPlane = near;
        _camera.FarClipPlane = far;
        _camera.VerticalFieldOfView = Math.Clamp(verticalFieldOfView * 360f, 1f, 170f);   // Stride's CameraComponent takes degrees

        view = _view;
        return _entity;
    }

    static global::Stride.Input.IMouseDevice? FirstMouse(global::Stride.Input.IInputSource source)
    {
        foreach (var d in source.Devices.Values)
            if (d is global::Stride.Input.IMouseDevice m) return m;
        return null;
    }
}

/// <summary>Drag the globe as MapLibre GL JS drags it: zoomed out the map follows the cursor, near the ground the place you grab stays under it.</summary>
/// <remarks>
/// Position and Dragging come from a Mouse [Stride.Input] node: its Position in Projection and Left Pressed.
/// Let go while moving and the globe glides on, slowing, as MapLibre's.
/// </remarks>
[ProcessNode(Name = "Drag", Category = "Globe")]
public sealed class GlobeDragNode
{
    GlobeView.DragSession? _drag;
    bool _was, _sawRay;
    int _frames;
    readonly ILogger _logger;
    // inertia (Engine/Camera/Inertia.cs): the drag's frames, the glide after it
    readonly GestureRecord _record = new();
    DragGlide? _glide;
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    double _time, _lastX, _lastY;

    public GlobeDragNode(NodeContext nodeContext) => _logger = nodeContext.GetLogger();

    /// <param name="view">From GlobeCamera.</param>
    /// <param name="position">The cursor in projection space, -1..1 - Mouse's Position in Projection.</param>
    /// <param name="dragging">True while the button is held.</param>
    /// <param name="inertia">Glide on after a drag let go while moving.</param>
    // Not "View": an input and an output of one name made the patch generator wire GlobeCamera's View
    // into Drag's OUTPUT, and Drag received null every frame (NOTES.md 2026-11-09). VL.Mapsui's Drag
    // calls its output Result for the same reason.
    [return: Pin(Name = "Result")]
    public GlobeView? Update(GlobeView? view, Vector2 position = default, bool dragging = false, bool inertia = true)
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _time;
        _time = now;
        if (view is null) return view;
        // Proof of life: once, the first frame a ray arrives, and once after 300 frames whatever it is
        // - so a log that shows neither says this node never ran, one that shows a zero ray says the
        // Mouse never heard the window.
        _frames++;
        if (!_sawRay && position != Vector2.Zero) { _sawRay = true; _logger.LogDebug("Globe Drag: first cursor {P} at frame {F}", position, _frames); }
        if (_frames == 300) _logger.LogDebug("Globe Drag: alive, 300 frames, cursor {P}, dragging {D}, height {H:F0} m", position, dragging, view.Height);
        var camDir = view.CameraDirectionFromProjection(position.X, position.Y);
        // Logged on the press and release edges only: the first rung 4 of this node showed a drag
        // doing nothing, and the log is where a patch nobody is watching can say why.
        if (dragging != _was)
        {
            _was = dragging;
            _logger.LogDebug("Globe Drag: {State}, cursor {P}, grabbed {Hit}", dragging ? "press" : "release", position,
                dragging ? view.PickDir(camDir)?.ToString() ?? "space" : "-");
            if (!dragging && _drag is not null)
            {
                var moved = _record.Release(now);
                _glide = inertia ? DragGlide.Start(_drag, view, _lastX, _lastY, moved) : null;
                if (_glide is null) GlobeViewLog.Write(_logger, view);   // else where the glide ends
            }
        }
        if (!dragging)
        {
            _drag = null;
            if (_glide is { Active: true } glide)
            {
                glide.Step(view, dt);
                if (!glide.Active) { _glide = null; GlobeViewLog.Write(_logger, view); }
            }
            return view;
        }
        _glide = null;
        // pixels, y down, from projection space (y up)
        double x = (position.X + 1) / 2 * view.Width, y = (1 - position.Y) / 2 * view.Height_px;
        // the rule is chosen at the press (GlobeView.DragSession): zoomed out GL JS's globe pan, near the
        // ground the grab - pressed in space, the horizon's nearest point is held (GlobeView.HorizonToward)
        if (_drag is null)
        {
            _drag = new GlobeView.DragSession(view, x, y, camDir);
            _record.Clear();
            _record.Record(now, 0, 0);
        }
        else
        {
            _record.Record(now, x - _lastX, y - _lastY);
            _drag.Move(view, x, y, camDir);
        }
        _lastX = x; _lastY = y;
        return view;
    }
}

/// <summary>Turn and tilt the view about its centre: drag sideways to turn, up and down to tilt.</summary>
/// <remarks>
/// Position and Dragging come from a Mouse [Stride.Input] node: its Position in Projection and Right Pressed.
/// Let go while moving and the view turns on, slowing; let go within 7 degrees of north and it turns back to north.
/// </remarks>
// MapLibre's DragRotate handler (right button: x turns the bearing, y the pitch), chosen by the user
// on 2026-11-21. The centre stays where it is - the view's state is centred on it (GlobeView.Tilt).
// 2026-12-23 (the user: right drags "走歪", and north hard to get back): MapLibre's speeds and its snap to north.
// maplibre-gl-js src/ui/handler/mouse.ts: rotateSpeed 0.8 degrees of bearing a pixel, pitchSpeed -0.5 degrees a pixel
// (y down) - per pixel, so the same hand turns the same in any window; ours was 180 degrees a screen width, about
// 0.14 a pixel in a 1263-px window, and tilted 0.1 a pixel. handler_manager.ts: at a gesture's end a bearing inside
// (-bearingSnap, bearingSnap), 7 by default (map.ts), is turned to 0 by resetNorth - rotateTo over 1000 ms,
// defaultEasing (camera.ts). MapLibre's default movement is 'circular' (above the centre a drag right turns the
// other way); ours stays 'linear', which the user chose on 2026-11-21 after the other felt reversed.
[ProcessNode(Name = "DragRotate", Category = "Globe")]
public sealed class GlobeDragRotateNode
{
    /// <summary>MapLibre's rotateSpeed: degrees of heading a pixel of horizontal drag.</summary>
    internal const double DegreesPerPixelTurn = 0.8;
    /// <summary>MapLibre's pitchSpeed: degrees of tilt a pixel of vertical drag.</summary>
    internal const double DegreesPerPixelTilt = 0.5;

    Vector2? _last;
    readonly NorthSnap _snap = new();
    readonly GestureRecord _record = new();
    RotateGlide? _glide;
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    double _time;
    readonly ILogger _logger;

    public GlobeDragRotateNode(NodeContext nodeContext) => _logger = nodeContext.GetLogger();

    /// <param name="view">From GlobeCamera, or through Drag and ZoomByWheel.</param>
    /// <param name="position">The cursor in projection space, -1..1 - Mouse's Position in Projection.</param>
    /// <param name="dragging">True while the button is held - Mouse's Right Pressed.</param>
    /// <param name="speed">1 turns and tilts as fast as MapLibre: 0.8 degrees a pixel sideways, 0.5 up and down; 2 twice that.</param>
    /// <param name="inertia">Turn and tilt on after a drag let go while moving.</param>
    [return: Pin(Name = "Result")]
    public GlobeView? Update(GlobeView? view, Vector2 position = default, bool dragging = false, float speed = 1f, bool inertia = true)
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _time;
        _time = now;
        if (view is null) return view;
        if (!dragging)
        {
            if (_last is not null)
            {
                _logger.LogDebug("Globe DragRotate: release, heading {H:F1}, tilt {T:F1}", view.Heading, view.Tilt);
                var moved = _record.Release(now);
                // a glide ending near north ends at north (RotateGlide); without one the snap turns it back
                _glide = inertia ? RotateGlide.Start(view, moved) : null;
                if (_glide is null) _snap.Release(view);
                if (_glide is null && !_snap.Active) GlobeViewLog.Write(_logger, view);
            }
            _last = null;
            if (_glide is { Active: true } glide)
            {
                glide.Step(view, dt);
                if (!glide.Active) { _glide = null; GlobeViewLog.Write(_logger, view); }
            }
            else if (_snap.Active && _snap.Step(view, dt) && !_snap.Active) GlobeViewLog.Write(_logger, view);
            return view;
        }
        _snap.Cancel();
        _glide = null;
        if (_last is not { } last)
        {
            _logger.LogDebug("Globe DragRotate: press, cursor {P}", position);
            _last = position;
            _record.Clear();
            _record.Record(now, 0, 0);
            return view;
        }
        var (dh, dtilt) = Turn(position - last, view.Width, view.Height_px, speed);
        _last = position;
        _record.Record(now, dh, dtilt);
        view.RotateBy(dh, dtilt);
        return view;
    }

    // Projection space spans 2 across the window: a move of delta is delta / 2 of the width in pixels, y up. Dragging
    // RIGHT RAISES the heading - the view turns to look right - as MapLibre (linear), Mapbox, deck.gl and Cesium do.
    // The first version lowered it ("the map turns with the cursor"): true only for the half of the screen above the
    // pivot, which a tilted view is mostly made of, so the horizon ran against the hand (the user, 2026-11-21: "我的鼠标
    // 往左转，但是地球的视野是往右看…体感上面是反的"). Dragging up tilts toward the horizon, as MapLibre, Mapbox and deck.gl do.
    internal static (double heading, double tilt) Turn(Vector2 delta, double widthPx, double heightPx, double speed = 1)
        => (delta.X / 2.0 * widthPx * DegreesPerPixelTurn * speed, delta.Y / 2.0 * heightPx * DegreesPerPixelTilt * speed);
}

// MapLibre's snap to north at the end of a gesture (handler_manager.ts, camera.ts resetNorth): a heading inside
// +-7 degrees, not 0, is turned to 0 over a second, eased as FlyTo; a new right drag or anything else turning the
// view ends it where it is.
internal sealed class NorthSnap
{
    internal const double Degrees = 7, Seconds = 1;
    double _from, _t, _wrote;

    public bool Active { get; private set; }

    public void Release(GlobeView view)
    {
        Active = view.Heading != 0 && Math.Abs(view.Heading) < Degrees;
        _from = view.Heading; _t = 0; _wrote = view.Heading;
    }

    public void Cancel() => Active = false;

    /// <summary>One frame of the turn back; false when it is not turning.</summary>
    public bool Step(GlobeView view, double dt)
    {
        if (!Active) return false;
        if (view.Heading != _wrote) { Active = false; return false; }   // turned by something else meanwhile
        _t += Math.Max(0, dt);
        double k = Navigation.Ease(Math.Min(1, _t / Seconds));
        view.RotateBy(_from * (1 - k) - view.Heading, 0);
        _wrote = view.Heading;
        if (_t >= Seconds) { view.Heading = 0; Active = false; }
        return true;
    }
}

/// <summary>Zoom toward the cursor by a fixed fraction of a zoom level per wheel notch, never below Min Height.</summary>
/// <remarks>Position and Wheel Delta come from a Mouse [Stride.Input] node: its Position in Projection and Mouse Wheel Delta.</remarks>
[ProcessNode(Name = "ZoomByWheel", Category = "Globe")]
public sealed class GlobeZoomByWheelNode
{
    readonly ILogger _logger;
    readonly WheelSmoother _smoother = new();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    double _last;

    public GlobeZoomByWheelNode(NodeContext nodeContext) => _logger = nodeContext.GetLogger();
    bool _zooming;

    /// <param name="view">From GlobeCamera.</param>
    /// <param name="position">The cursor in projection space, -1..1 - Mouse's Position in Projection.</param>
    /// <param name="wheelDelta">The wheel's change this frame.</param>
    /// <param name="notchSize">How much Wheel Delta one notch is.</param>
    /// <param name="levelsPerNotch">Zoom levels per notch: 1 halves the height, 0.25 divides it by 1.19.</param>
    /// <param name="smoothing">Seconds a notch takes to play out. 0: at once.</param>
    [return: Pin(Name = "Output")]
    public GlobeView? Update(GlobeView? view, Vector2 position = default, float wheelDelta = 0f, float notchSize = 1f, float levelsPerNotch = 0.25f, float smoothing = 0.15f)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = now - _last;
        _last = now;
        if (view is null || notchSize == 0) return view;
        // Measured in the web globes' source, 2026-11-09: MapLibre steps 0.151 zoom levels per wheel
        // notch and eases it over ~200 ms; Cesium ~6.5 % of the height (~0.1 level), then inertia.
        // Ours was 0.5 level applied in one frame: "滚一个就拉近了很多，没有谷歌地球啊，maplibre之类得做得顺滑"
        // (the user, 2026-11-20; one notch is Wheel Delta 1, read from this node's log). So: a smaller
        // step, and every notch played out over Smoothing seconds instead of in one frame.
        if (wheelDelta != 0)
        {
            _smoother.Add(levelsPerNotch * wheelDelta / notchSize);
            _logger.LogDebug("Globe ZoomByWheel: delta {Delta}, pending {Pending:F2} levels, cursor {P}, height {H:F0} m", wheelDelta, _smoother.Pending, position, view.Height);
        }
        var levels = _smoother.Step(dt, smoothing);
        // the wheel's zoom played out: where it ended
        if (levels == 0 && _zooming) { _zooming = false; GlobeViewLog.Write(_logger, view); }
        if (levels == 0) return view;
        _zooming = true;
        var before = view.Height;
        view.ZoomAt(view.CameraDirectionFromProjection(position.X, position.Y), Math.Pow(0.5, levels));
        // At Min or Max Height the rest of the wheel has nowhere to go: drop it, or it plays out later
        // as a zoom the user did not ask for when they turn back.
        if (view.Height == before) _smoother.Clear();
        return view;
    }
}

/// <summary>Zoom levels asked for by the wheel and not yet applied, played out exponentially over time.</summary>
internal sealed class WheelSmoother
{
    public double Pending { get; private set; }

    public void Add(double levels) => Pending += levels;

    public void Clear() => Pending = 0;

    /// <summary>The levels to apply this frame: all of them when <paramref name="seconds"/> is 0, else the share an exponential with that time constant covers in <paramref name="dt"/>.</summary>
    public double Step(double dt, double seconds)
    {
        if (Pending == 0) return 0;
        double share = seconds <= 0 ? 1 : 1 - Math.Exp(-Math.Max(0, dt) / (seconds / 3));   // ~95 % within Smoothing
        var step = Pending * share;
        if (Math.Abs(Pending - step) < 1e-4) step = Pending;                                // finish, do not crawl
        Pending -= step;
        return step;
    }
}

// After every gesture, the view in the log as MapLibre's hash: "the problem was at 15:42" is then a
// place, a heading and a tilt that a test can load (GlobeView.TryApplyHash) - the user's request,
// 2026-11-22: "你得给我一种方式让我告诉你我的camera在什么位置，什么角度".
static class GlobeViewLog
{
    internal static void Write(ILogger logger, GlobeView view)
        => logger.LogInformation("Globe view: {Hash} - eye {Eye:F0} m up, zoom {Zoom:F2}", view.Hash(), view.EyeAltitude,
            GlobeView.ZoomOf(view.GroundResolution(), view.Latitude));
}
