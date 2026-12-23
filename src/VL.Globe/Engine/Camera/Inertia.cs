using System;
using System.Collections.Generic;

namespace VL.Globe.Engine.Camera;

// Inertia (2026-12-23, the user: "想做惯性，毕竟这样更有趣一点"), as maplibre-gl-js src/ui/handler_inertia.ts:
// every frame of a gesture is recorded with its time; at the release the movement over the last 60 ms (at least the
// last two frames, nothing older than 160 ms) divided by the time from the first of them to the release is the
// speed - a hand held still before letting go glides less, down to not at all. Pan and pitch glide by
// calculateEasing (a deceleration, linearity 0.3, eased by bezier(0, 0, 0.3, 1)); the bearing by calculateFriction
// (its speed halves every 140 ms until 1 degree a second; slower than 60 degrees a second it does not glide).
// The wheel records nothing: MapLibre's scroll zoom has no inertia, and ours is already eased (WheelSmoother).

/// <summary>The frames of one gesture, and the glide they leave at its release.</summary>
internal sealed class GestureRecord
{
    const double BufferCutoff = 0.160, VelocityWindow = 0.060;   // seconds, MapLibre's BUFFER_CUTOFF and VELOCITY_WINDOW
    readonly List<(double Time, double A, double B)> _frames = new();

    public void Clear() => _frames.Clear();

    /// <summary>One frame of the gesture at <paramref name="now"/> seconds: what it moved, in two quantities.</summary>
    public void Record(double now, double a, double b)
    {
        Drain(now);
        _frames.Add((now, a, b));
    }

    void Drain(double now)
    {
        while (_frames.Count > 0 && now - _frames[0].Time > BufferCutoff) _frames.RemoveAt(0);
    }

    /// <summary>The movement over the velocity window and the seconds it took up to <paramref name="now"/>; null when there was none.</summary>
    // HandlerInertia._onMoveEnd: the first entry only marks where the interval starts; its delta happened before it
    public (double A, double B, double Seconds)? Release(double now)
    {
        Drain(now);
        if (_frames.Count < 2) { Clear(); return null; }
        int first = Math.Max(0, _frames.Count - 2);
        while (first > 0 && _frames[first - 1].Time >= now - VelocityWindow) first--;
        double a = 0, b = 0;
        for (int i = first + 1; i < _frames.Count; i++) { a += _frames[i].A; b += _frames[i].B; }
        double seconds = now - _frames[first].Time;
        Clear();
        if ((a == 0 && b == 0) || seconds <= 0) return null;
        return (a, b, seconds);
    }
}

/// <summary>MapLibre's glide functions: how far a released movement goes on, in how long, eased how.</summary>
internal static class Inertia
{
    const double Linearity = 0.3;

    // defaultPanInertiaOptions / defaultPitchInertiaOptions; bearingFrictionOptions
    internal const double PanDeceleration = 2500, PanMaxSpeed = 1400;    // pixels
    internal const double PitchDeceleration = 1000, PitchMaxSpeed = 90;  // degrees
    internal const double BearingHalfLife = 0.140, BearingMinSpeed = 60, BearingMaxSpeed = 1200, BearingStopSpeed = 1;

    /// <summary>calculateEasing: a movement of <paramref name="amount"/> over <paramref name="seconds"/> goes on by Amount, over Seconds.</summary>
    public static (double Amount, double Seconds) Easing(double amount, double seconds, double deceleration, double maxSpeed)
    {
        double speed = Math.Clamp(amount * Linearity / seconds, -maxSpeed, maxSpeed);
        double duration = Math.Abs(speed) / (deceleration * Linearity);
        return (speed * duration / 2, duration);
    }

    /// <summary>The easing of <see cref="Easing"/>: MapLibre's bezier(0, 0, 0.3, 1), fast at first.</summary>
    public static double EaseOut(double t) => Navigation.CubicBezier(0, 0, 0.3, 1, t);

    /// <summary>calculateFriction: the bearing's glide, or null when it turned slower than 60 degrees a second.</summary>
    public static (double Amount, double Seconds, Func<double, double> Ease)? Friction(double amount, double seconds)
    {
        double speed = Math.Clamp(amount / seconds, -BearingMaxSpeed, BearingMaxSpeed);
        if (Math.Abs(speed) < BearingMinSpeed) return null;
        double duration = BearingHalfLife * Math.Log2(Math.Abs(speed) / BearingStopSpeed);
        double Travelled(double t) => 1 - Math.Pow(2, -t * duration / BearingHalfLife);
        double total = Travelled(1);
        return (speed * BearingHalfLife / Math.Log(2) * total, duration, t => Travelled(Math.Clamp(t, 0, 1)) / total);
    }
}

/// <summary>A drag's glide after the release: the cursor goes on along its last direction, slowing, and the drag follows it.</summary>
// MapLibre eases the camera to where the pan would end (panInertia: the globe's computeGlobePanCenter, Mercator's
// offset, kept short of the horizon); here the drag itself is continued with a cursor that moves on, so the glide
// is the same rule as the drag - GL JS's globe pan at globe scale, the grab near the ground. It stops where that
// cursor leaves the ground (Mercator's horizon guard), and when anything else moves the view.
internal sealed class DragGlide
{
    readonly GlobeView.DragSession _drag;
    readonly double _x0, _y0, _dx, _dy, _amount, _seconds;
    double _t;
    int _moves;

    public bool Active { get; private set; }

    DragGlide(GlobeView.DragSession drag, GlobeView view, double x, double y, double dx, double dy, double amount, double seconds)
    {
        _drag = drag; _x0 = x; _y0 = y; _dx = dx; _dy = dy; _amount = amount; _seconds = seconds;
        _moves = view.Moves;
        Active = true;
    }

    /// <summary>The glide of a drag released at pixel (x, y) after <paramref name="moved"/>; null when it does not glide.</summary>
    public static DragGlide? Start(GlobeView.DragSession drag, GlobeView view, double x, double y, (double A, double B, double Seconds)? moved)
    {
        if (moved is not { } m) return null;
        double length = Math.Sqrt(m.A * m.A + m.B * m.B);
        var (amount, seconds) = Inertia.Easing(length, m.Seconds, Inertia.PanDeceleration, Inertia.PanMaxSpeed);
        if (amount < 0.5 || seconds <= 0) return null;
        return new DragGlide(drag, view, x, y, m.A / length, m.B / length, amount, seconds);
    }

    /// <summary>One frame, <paramref name="dt"/> seconds on.</summary>
    public void Step(GlobeView view, double dt)
    {
        if (!Active) return;
        if (view.Moves != _moves) { Active = false; return; }   // a wheel, a FlyTo, another drag: they win
        _t += Math.Max(0, dt);
        double s = _amount * Inertia.EaseOut(Math.Min(1, _t / _seconds));
        double x = _x0 + _dx * s, y = _y0 + _dy * s;
        var camDir = view.CameraDirection(x, y);
        if (!_drag.GlobeControls && view.PickGround(camDir) is null) { Active = false; return; }
        _drag.Move(view, x, y, camDir);
        _moves = view.Moves;
        if (_t >= _seconds) Active = false;
    }
}

/// <summary>A DragRotate's glide after the release, the turn back to north folded in.</summary>
// HandlerInertia: bearing by friction (at most 179 degrees more), pitch by easing; one duration and easing for both,
// the longer one's (extendDuration). handler_manager.ts: a glide ending inside the bearing snap ends at north.
// Without a glide, NorthSnap turns a heading inside it back as before (resetNorth).
internal sealed class RotateGlide
{
    readonly double _heading0, _tilt0, _dHeading, _dTilt, _seconds;
    readonly Func<double, double> _ease;
    double _t;
    int _moves;

    public bool Active { get; private set; }

    RotateGlide(GlobeView view, double dHeading, double dTilt, double seconds, Func<double, double> ease)
    {
        _heading0 = view.Heading; _tilt0 = view.Tilt; _dHeading = dHeading; _dTilt = dTilt; _seconds = seconds; _ease = ease;
        _moves = view.Moves;
        Active = true;
    }

    /// <summary>The glide of a turn and tilt released after <paramref name="moved"/> (A heading, B tilt, in degrees); null when it does not glide.</summary>
    public static RotateGlide? Start(GlobeView view, (double A, double B, double Seconds)? moved)
    {
        if (moved is not { } m) return null;
        double seconds = 0, dHeading = 0, dTilt = 0;
        Func<double, double> ease = Inertia.EaseOut;
        if (m.A != 0 && Inertia.Friction(m.A, m.Seconds) is { } turn)
        {
            dHeading = Math.Clamp(turn.Amount, -179, 179);
            seconds = turn.Seconds; ease = turn.Ease;
        }
        if (m.B != 0)
        {
            var (amount, s) = Inertia.Easing(m.B, m.Seconds, Inertia.PitchDeceleration, Inertia.PitchMaxSpeed);
            dTilt = amount;
            if (s > seconds) { seconds = s; ease = Inertia.EaseOut; }
        }
        if (seconds <= 0 || (dHeading == 0 && dTilt == 0)) return null;
        double end = Navigation.WrapHeading(view.Heading + dHeading);
        if (end != 0 && Math.Abs(end) < NorthSnap.Degrees) dHeading -= end;   // it would end near north: at north
        return new RotateGlide(view, dHeading, dTilt, seconds, ease);
    }

    /// <summary>One frame, <paramref name="dt"/> seconds on.</summary>
    public void Step(GlobeView view, double dt)
    {
        if (!Active) return;
        if (view.Moves != _moves) { Active = false; return; }
        _t += Math.Max(0, dt);
        double k = _ease(Math.Min(1, _t / _seconds));
        double heading = Navigation.WrapHeading(_heading0 + _dHeading * k), tilt = _tilt0 + _dTilt * k;
        view.RotateBy(Navigation.WrapHeading(heading - view.Heading), tilt - view.Tilt);
        _moves = view.Moves;
        if (_t >= _seconds) Active = false;
    }
}
