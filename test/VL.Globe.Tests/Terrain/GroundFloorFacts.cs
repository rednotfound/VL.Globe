namespace VL.Globe.Tests.Terrain;

// ROADMAP 0.2 step 1.4: with the ground's height known (GlobeView.Ground, written by Globe), the camera's floor and
// its near plane are above the ground, not above the sphere - at the Matterhorn the sphere is 4.5 km below.
public class GroundFloorFacts
{
    static GlobeView At(double height, double ground, double tilt = 0)
    {
        var v = new GlobeView { Longitude = 7.6586, Latitude = 45.9763, Tilt = tilt, TiltByZoomLimit = false, Ground = ground };
        v.SetHeight(height);
        return v;
    }

    [Fact]
    public void TheFloorIsMinHeightAboveTheGround()
    {
        var v = At(100, 4478);
        Assert.Equal(4478 + v.MinHeight, v.Height, 1e-6);
        var tilted = At(100, 4478, tilt: 60);
        Assert.Equal((4478 + v.MinHeight) / 0.5, tilted.Height, 1e-6);
    }

    [Fact]
    public void WithoutTerrainTheFloorIsWhereItWas()
    {
        var v = At(5, 0);
        Assert.Equal(v.MinHeight, v.Height, 1e-9);
    }

    [Fact]
    public void TheNearPlaneIsATenthOfTheHeightAboveTheGround()
    {
        var v = At(5000, 4478);
        var (near, _) = v.ClipPlanes();
        double metres = near / v.Radius * GlobeCoordinates.EarthRadius;
        Assert.Equal((5000 - 4478) * 0.1, metres, 0.5);
    }
}
