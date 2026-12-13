using VL.Globe;

namespace VL.Globe.Tests.Camera;

// Terrain step 3 (docs/ROADMAP.md 0.2): the camera on the ground the Terrain input draws. The centre of the view
// lies on the ground at rest (MapLibre's centerClampedToGround) without the screen moving; a drag and the wheel hold
// the place grabbed on the ground; the eye stays Min Height above the ground under it.
public class GroundCameraFacts
{
    const double Lon = 7.66, Lat = 45.98;   // a made-up 2400 m mountain round a place in the Alps

    static double Mountain(double lon, double lat)
        => 2400 * Math.Exp(-(Math.Pow((lon - Lon) * 40, 2) + Math.Pow((lat - Lat) * 40, 2)));

    static GlobeView View(double h, double tilt, double heading, double lonOffset = 0)
    {
        var v = new GlobeView { MinHeight = 20, Longitude = Lon + lonOffset, Latitude = Lat, Heading = heading, Tilt = tilt, Width = 800, Height_px = 600 };
        v.GroundAt = Mountain;
        v.Ground = 2400;   // the Globe's floor: the eye above the highest ground near it, here the peak
        v.SetHeight(h);
        return v;
    }

    static double Metres(double sceneUnits) => sceneUnits * GlobeCoordinates.EarthRadius;

    static D3 GroundPoint(GlobeView v, double x, double y)
    {
        var hit = v.PickGround(v.CameraDirection(x, y))!.Value;
        return hit.Direction * (1 + hit.Height / GlobeCoordinates.EarthRadius);
    }

    [Theory]
    [InlineData(5000, 0, 0, 0)] [InlineData(5000, 50, 30, 0)] [InlineData(3000, 60, -120, 0.02)] [InlineData(800, 30, 200, 0.01)]
    public void SettlingOnTheGroundMovesNothingOnTheScreen(double h, double tilt, double heading, double lonOffset)
    {
        var v = View(h, tilt, heading, lonOffset);
        var (eye, fwd, up) = v.Pose();
        var corner = GroundPoint(v, 100, 80);
        Assert.True(v.SettleOnGround(), "the centre was at sea level under a mountain");
        var (eye2, fwd2, up2) = v.Pose();
        Assert.True(Metres((eye2 - eye).Length) < 1e-3, $"the eye moved {Metres((eye2 - eye).Length):F4} m");
        Assert.True((fwd2 - fwd).Length < 1e-9 && (up2 - up).Length < 1e-9, "the eye turned");
        Assert.True(Metres((GroundPoint(v, 100, 80) - corner).Length) < 1e-2, "a corner of the screen shows another place");
        // the centre is now on the ground, and the distance to it is the height
        Assert.Equal(Mountain(v.Longitude, v.Latitude), v.CenterElevation, 2);
        Assert.True(v.CenterElevation > 100, $"{v.CenterElevation} m: not on the mountain");
        Assert.False(v.SettleOnGround(), "a second settle moved it again");
    }

    [Fact]
    public void WithoutTerrainTheCentreGoesBackToTheSphere()
    {
        var v = View(5000, 40, 10);
        v.SettleOnGround();
        var (eye, _, _) = v.Pose();
        v.GroundAt = null;
        Assert.True(v.SettleOnGround());
        Assert.Equal(0, v.CenterElevation);
        Assert.True(Metres((v.Pose().eye - eye).Length) < 1e-3);
    }

    [Theory]
    [InlineData(4000, 0)] [InlineData(4000, 45)] [InlineData(1500, 55)]
    public void ADragHoldsThePlaceGrabbedOnTheGround(double h, double tilt)
    {
        var v = View(h, tilt, 20, 0.01);
        v.SettleOnGround();
        var grabbed = GroundPoint(v, 300, 350);
        var drag = new GlobeView.DragSession(v, 300, 350);
        Assert.False(drag.GlobeControls);
        for (int k = 1; k <= 20; k++) drag.Move(v, 300 + 8 * k, 350 - 5 * k);
        var now = GroundPoint(v, 460, 250);
        Assert.True(Metres((now - grabbed).Length) < 0.5, $"{Metres((now - grabbed).Length):F2} m from the place grabbed");
    }

    [Theory]
    [InlineData(4000, 0)] [InlineData(4000, 50)]
    public void TheWheelZoomsTowardTheGroundUnderTheCursor(double h, double tilt)
    {
        var v = View(h, tilt, -30, 0.005);
        v.SettleOnGround();
        var under = GroundPoint(v, 500, 380);
        for (int k = 0; k < 8; k++) v.ZoomAt(500, 380, 0.85);
        var now = GroundPoint(v, 500, 380);
        Assert.True(Metres((now - under).Length) < 0.5, $"{Metres((now - under).Length):F2} m from the place under the cursor");
    }

    [Fact]
    public void ZoomingIntoTheMountainStopsMinHeightAboveIt()
    {
        var v = View(6000, 0, 0);
        v.SettleOnGround();
        for (int k = 0; k < 60; k++)
        {
            v.ZoomAt(400, 300, 0.7);
            v.Ground = Mountain(v.Longitude, v.Latitude);   // what the Globe sets each frame
            v.SettleOnGround();
        }
        double eyeAboveGround = v.EyeAltitude - Mountain(v.Longitude, v.Latitude);
        Assert.InRange(eyeAboveGround, 19, 25);
    }

    [Fact]
    public void AnAskedForPlaceIsOnTheGroundThere()
    {
        var v = View(8000, 30, 0, 0.3);
        Assert.True(v.TryApplyHash($"#14/{Lat}/{Lon}/0/30"));
        Assert.Equal(2400, v.CenterElevation, 0);
        new VL.Globe.Engine.Camera.ViewState(Lon + 0.3, Lat, 3000, 0, 0).ApplyTo(v);
        Assert.Equal(Mountain(Lon + 0.3, Lat), v.CenterElevation, 6);
    }
}
