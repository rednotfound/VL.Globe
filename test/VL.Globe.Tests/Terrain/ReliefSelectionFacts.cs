using Stride.Core.Mathematics;

namespace VL.Globe.Tests.Terrain;

// ROADMAP 0.2: tiles are chosen on the terrain, not on the sphere. The user's view south of Fuji's summit, 2026-11-28
// (#13.03/35.40339/138.73459/1.3/45.5, the eye 6520 m up): culled at sea level, the slope below the eye was outside
// the frustum and drawn as a hole to the globe's colour.
public class ReliefSelectionFacts
{
    [Fact]
    public void TheSlopeUnderATiltedEyeIsChosenWithItsRelief()
    {
        const double FovY = Math.PI / 4, W = 1920, H = 1010;
        var v = new GlobeView { Width = W, Height_px = H, FovY = FovY, TiltByZoomLimit = false };
        v.ProjX = 1 / Math.Tan(FovY / 2) / (W / H); v.ProjY = 1 / Math.Tan(FovY / 2);
        Assert.True(v.TryApplyHash("#13.03/35.40339/138.73459/1.3/45.5"));
        var (eye, _, _) = v.Pose();
        var view = v.ViewMatrix();
        var (near, far) = v.ClipPlanes();
        var vp = view * Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), near, far);
        var frustum = new BoundingFrustum(ref vp);

        var flat = new TileSelector().Select(eye.ToVector3(), frustum, FovY, H, 1f);
        var raised = new TileSelector { Relief = _ => 3800 }.Select(eye.ToVector3(), frustum, FovY, H, 1f);

        // the summit, below the eye and ahead of it: its ground is in view, the sphere under it is not
        static bool Covers(List<TileKey> tiles, double lon, double lat) => tiles.Any(t =>
        {
            int n = t.TilesPerSide;
            return t.X == (int)((lon + 180) / 360 * n) && t.Y == (int)(TileGeometry.MercatorY(lat) * n);
        });
        Assert.True(raised.Count > flat.Count);
        Assert.True(Covers(raised, 138.7274, 35.3606));
    }

    // The user's view at Fuji's south-west foot, 2026-11-28 (#15.03/35.37152/138.58189/1.1/12.1, the eye 2268 m up,
    // the ground ~800 m): with the distance shortened by the relief it wanted 298 tiles, and the street map came 30 s
    // late. By the ground at each tile's nearest point it wants about what the same eye above flat ground would.
    [Fact]
    public void ReliefDoesNotRefineTilesThatAreNotNear()
    {
        const double FovY = Math.PI / 4, W = 1920, H = 1010, Ground = 800;
        var v = new GlobeView { Width = W, Height_px = H, FovY = FovY, TiltByZoomLimit = false };
        v.ProjX = 1 / Math.Tan(FovY / 2) / (W / H); v.ProjY = 1 / Math.Tan(FovY / 2);
        Assert.True(v.TryApplyHash("#15.03/35.37152/138.58189/1.1/12.1"));
        var (eye, _, _) = v.Pose();
        var vp = v.ViewMatrix() * Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), 1e-7f, 0.01f);
        var frustum = new BoundingFrustum(ref vp);
        var onTerrain = new TileSelector { Relief = _ => 3800, GroundAt = (_, _) => Ground }.Select(eye.ToVector3(), frustum, FovY, H, 1f);
        // the same eye, the same height above a flat ground
        var lowered = eye * (1 - Ground / TileGeometry.EarthRadius / eye.Length);
        var flat = new TileSelector().Select(lowered.ToVector3(), frustum, FovY, H, 1f);
        // a relief of 3800 m everywhere (the DEM tile's highest, here Fuji's slope) takes in more of the view's edge: 151 to 100; was 298+
        Assert.True(onTerrain.Count < flat.Count * 1.6 + 10, $"{onTerrain.Count} tiles on terrain, {flat.Count} flat");
    }
}
