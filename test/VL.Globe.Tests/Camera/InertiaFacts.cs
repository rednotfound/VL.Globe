using System.Globalization;

namespace VL.Globe.Tests.Camera;

// Inertia (Engine/Camera/Inertia.cs, 2026-12-23), as maplibre-gl-js src/ui/handler_inertia.ts.
public class InertiaFacts
{
    static GlobeView View(string hash)
    {
        const double FovY = Math.PI / 4;
        var v = new GlobeView { MinHeight = 1, Width = 1200, Height_px = 800, FovY = FovY, TiltByZoomLimit = false };
        v.ProjX = 1 / Math.Tan(FovY / 2) / (1200.0 / 800); v.ProjY = 1 / Math.Tan(FovY / 2);
        Assert.True(v.TryApplyHash(hash));
        return v;
    }

    // a gesture of `frames` frames at 60 a second, each moving (a, b), released `still` seconds after the last
    static (double A, double B, double Seconds)? Gesture(int frames, double a, double b, double still = 0)
    {
        var r = new GestureRecord();
        r.Record(0, 0, 0);
        for (int i = 1; i <= frames; i++) r.Record(i / 60.0, a, b);
        return r.Release(frames / 60.0 + still);
    }

    [Fact]
    public void TheSpeedIsTheLast60MillisecondsUpToTheRelease()
    {
        var m = Gesture(30, 10, -4)!.Value;
        // the frames inside 60 ms before the release, at least the last two: 4 frames, the first marking the start
        Assert.Equal(30, m.A, 9);
        Assert.Equal(-12, m.B, 9);
        Assert.Equal(3 / 60.0, m.Seconds, 9);
    }

    [Fact]
    public void AHandHeldStillBeforeLettingGoDoesNotGlide()
    {
        Assert.Null(Gesture(30, 10, 0, still: 0.2));   // everything older than 160 ms is forgotten
        var slower = Gesture(30, 10, 0, still: 0.05)!.Value;
        Assert.True(slower.A / slower.Seconds < 600, "held a moment: slower than it moved");
    }

    [Fact]
    public void ThePanAndPitchEasingIsMapLibres()
    {
        // calculateEasing: speed = 100 x 0.3 / 0.1 = 300; duration = 300 / (2500 x 0.3) = 0.4 s; amount = 300 x 0.4 / 2
        var (amount, seconds) = Inertia.Easing(100, 0.1, Inertia.PanDeceleration, Inertia.PanMaxSpeed);
        Assert.Equal(60, amount, 9);
        Assert.Equal(0.4, seconds, 9);
        // a flick faster than maxSpeed glides as if at it
        Assert.Equal(Inertia.Easing(1e6, 0.1, 2500, 1400), Inertia.Easing(1e7, 0.1, 2500, 1400));
        Assert.Equal(0, Inertia.EaseOut(0));
        Assert.Equal(1, Inertia.EaseOut(1));
        Assert.True(Inertia.EaseOut(0.25) > 0.5, "fast at first");
    }

    [Fact]
    public void TheBearingGlidesByFrictionAndNotWhenSlow()
    {
        Assert.Null(Inertia.Friction(5, 0.1));         // 50 degrees a second: below 60
        var (amount, seconds, ease) = Inertia.Friction(30, 0.1)!.Value;   // 300 degrees a second
        Assert.Equal(0.140 * Math.Log2(300), seconds, 9);
        Assert.Equal(300 * 0.140 / Math.Log(2) * (1 - 1 / 300.0), amount, 9);
        Assert.Equal(1, ease(1), 12);
        Assert.True(ease(0.2) > 0.5);
    }

    [Fact]
    public void ADragLetGoGlidesOnTheSameWayAndStops()
    {
        var v = View("#3/30/10/0/0");     // globe scale: GL JS's globe pan
        var drag = new GlobeView.DragSession(v, 600, 400);
        double x = 600;
        for (int i = 0; i < 10; i++) { x += 8; drag.Move(v, x, 400); }   // the map follows the cursor east: centre goes west
        double lon = v.Longitude;
        var glide = DragGlide.Start(drag, v, x, 400, Gesture(10, 8, 0))!;
        double last = lon;
        int frames = 0;
        while (glide.Active && frames++ < 600)
        {
            glide.Step(v, 1 / 60.0);
            Assert.True(v.Longitude <= last + 1e-12, "on the same way");
            last = v.Longitude;
        }
        Assert.False(glide.Active);
        Assert.True(lon - v.Longitude > 0.5, $"it glided {lon - v.Longitude:F3} degrees");
        Assert.Equal(30, v.Latitude, 6);
        Assert.InRange(frames, 2, 60);      // under a second at this speed
    }

    [Fact]
    public void AGlideStopsWhenAnythingElseMovesTheView()
    {
        var v = View("#3/30/10/0/0");
        var drag = new GlobeView.DragSession(v, 600, 400);
        var glide = DragGlide.Start(drag, v, 680, 400, Gesture(10, 8, 0))!;
        glide.Step(v, 1 / 60.0);
        v.ZoomAt(600, 400, 0.9);           // the wheel
        double lon = v.Longitude;
        glide.Step(v, 1 / 60.0);
        Assert.False(glide.Active);
        Assert.Equal(lon, v.Longitude);
    }

    [Fact]
    public void ADragNearTheGroundGlidesWhereTheGrabWouldGo()
    {
        var v = View("#16/35.68/139.76/0/50");    // street level, tilted: the grab
        var drag = new GlobeView.DragSession(v, 600, 500);
        Assert.False(drag.GlobeControls);
        double y = 500;
        for (int i = 0; i < 10; i++) { y += 6; drag.Move(v, 600, y); }   // pulled down: the view goes north
        double lat = v.Latitude;
        var glide = DragGlide.Start(drag, v, 600, y, Gesture(10, 0, 6))!;
        while (glide.Active) glide.Step(v, 1 / 60.0);
        Assert.True(v.Latitude > lat, "it went on north");
        Assert.Equal(0, v.Heading, 6);
    }

    [Fact]
    public void ATurnLetGoGlidesAndAGlideEndingNearNorthEndsAtNorth()
    {
        var v = View("#16/35.68/139.76/40/30");
        var turn = RotateGlide.Start(v, Gesture(10, 5, 0))!;   // 300 degrees a second to the right
        while (turn.Active) turn.Step(v, 1 / 60.0);
        Assert.True(v.Heading > 60, $"heading {v.Heading:F1}");
        Assert.Equal(30, v.Tilt, 6);

        // turning back toward north from -40, so it would end a few degrees past it: it ends at north
        var w = View("#16/35.68/139.76/-40/30");
        var m = Gesture(10, 1.7, 0)!.Value;                 // 102 degrees a second: a glide of ~20
        var f = Inertia.Friction(m.A, m.Seconds)!.Value;
        Assert.NotEqual(0, -40 + 20 + f.Amount, 3);
        Assert.InRange(-40 + 20 + f.Amount, -7, 7);       // the frames' 20 degrees, then the glide: inside the snap
        w.RotateBy(20, 0);
        var glide = RotateGlide.Start(w, m)!;
        while (glide.Active) glide.Step(w, 1 / 60.0);
        Assert.Equal(0, w.Heading, 9);
    }

    [Fact]
    public void ATiltLetGoGlidesWithinTheLimit()
    {
        var v = View("#16/35.68/139.76/0/20");
        // 180 degrees a second up: calculateEasing's speed 9 x 0.3 / 0.05 = 54, 0.18 s, 54 x 0.09 = 4.86 degrees more
        var glide = RotateGlide.Start(v, Gesture(10, 0, 3))!;
        while (glide.Active) glide.Step(v, 1 / 60.0);
        Assert.Equal(24.86, v.Tilt, 6);
        var steep = View("#16/35.68/139.76/0/55");
        var far = RotateGlide.Start(steep, Gesture(10, 0, 30))!;
        while (far.Active) far.Step(steep, 1 / 60.0);
        Assert.True(steep.Tilt <= steep.MaxTilt + 1e-9, $"tilt {steep.Tilt:F1}, limit {steep.MaxTilt}");
    }
}
