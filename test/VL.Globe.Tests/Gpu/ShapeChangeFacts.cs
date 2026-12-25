using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;
using VL.Globe.Tests.MapLibre;

namespace VL.Globe.Tests.Gpu;

// A FeatureLayer's content changed (a highlight wired to Pick, the cursor on another feature): GlobeNode makes a new GPU
// service, whose tiles take some frames to build. The old one is drawn until then (GpuLayer.Previous), as VectorTiles
// keeps its old style - without it the layer was blank for those frames, seen in vvvv as a flash (2026-12-25).
public class ShapeChangeFacts
{
    static readonly GeometryFactory F = new();

    static VectorTileService Service(double lon) =>
        new("shapes", System.Text.Encoding.UTF8.GetBytes(Engine.Styling.GeometryStyle.Json(
            new List<Geometry> { F.CreatePolygon(new[] { new Coordinate(lon, 35.67), new Coordinate(lon + 0.01, 35.67), new Coordinate(lon + 0.01, 35.69), new Coordinate(lon, 35.69), new Coordinate(lon, 35.67) }) },
            GlobeStyle.Resolve(null), null))) { LocalGlyphs = true };

    sealed class Scene : IDisposable
    {
        public readonly GpuVectorTiles Gpu = new();
        readonly List<TileKey> _tiles;
        readonly HashSet<TileKey> _wanted;
        readonly D3 _eye;
        readonly double _zoom, _height;
        int _frame;

        public Scene()
        {
            const double W = 200, H = 150, FovY = Math.PI / 4;
            var v = new GlobeView { MinHeight = 1, Width = W, Height_px = H, FovY = FovY, TiltByZoomLimit = false };
            v.ProjX = 1 / Math.Tan(FovY / 2) / (W / H); v.ProjY = 1 / Math.Tan(FovY / 2);
            Assert.True(v.TryApplyHash("#13/35.68/139.76/0/0"));
            var (eye, _, _) = v.Pose();
            var (near, far) = v.ClipPlanes();
            var vp = v.ViewMatrix() * Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), near, far);
            _tiles = new TileSelector { MaxZoom = 19 }.Select(eye.ToVector3(), new BoundingFrustum(ref vp), FovY, H, 1f).ToList();
            _wanted = _tiles.ToHashSet();
            _eye = eye;
            _height = v.HeightScene;
            _zoom = GlobeView.ZoomOf(_height * 2 * Math.Tan(FovY / 2) / H * 6378137, v.Latitude) - 1;
        }

        // one frame; the vertex buffers drawn
        public HashSet<object> Step(GpuLayer layer)
        {
            GpuFixtureRenderer.Locked(() => { Gpu.Update(GpuFixtureRenderer.Device, _tiles, _wanted, new[] { layer }, 1f, _eye, _zoom, ++_frame, _height); return 0; });
            return Gpu.Frame!.Items.Select(i => (object)i.Vertices).ToHashSet(ReferenceEqualityComparer.Instance);
        }

        public HashSet<object> UntilWhole(GpuLayer layer, VectorTileService service)
        {
            var until = DateTime.UtcNow.AddSeconds(30);
            HashSet<object> drawn;
            do { drawn = Step(layer); Thread.Sleep(10); } while (!Gpu.IsWhole(service) && DateTime.UtcNow < until);
            Assert.True(Gpu.IsWhole(service), "the service's tiles were not built in 30 s");
            return drawn;
        }

        public void Dispose() => Gpu.Dispose();
    }

    [Fact]
    public void TheOldContentIsDrawnUntilTheNewIsBuilt()
    {
        using var a = Service(139.75);
        using var b = Service(139.77);
        a.Start(); b.Start();
        using var scene = new Scene();
        var drawnA = scene.UntilWhole(new GpuLayer(a), a);
        Assert.NotEmpty(drawnA);
        // the content changes: every frame draws something, the old until the new is whole, then the new alone
        int frames = 0, oldFrames = 0;
        var until = DateTime.UtcNow.AddSeconds(30);
        HashSet<object> drawn;
        do
        {
            drawn = scene.Step(new GpuLayer(b, Previous: a));
            frames++;
            Assert.NotEmpty(drawn);
            if (drawn.Overlaps(drawnA)) oldFrames++;
            Thread.Sleep(10);
        } while (!scene.Gpu.IsWhole(b) && DateTime.UtcNow < until);
        Assert.True(scene.Gpu.IsWhole(b));
        Assert.True(oldFrames > 0, "the new content was whole on its first frame: nothing tested");
        Assert.False(drawn.Overlaps(drawnA), "once the new content is whole, the old is not drawn with it");
    }

    // what the test above guards against: without Previous a new service draws nothing on its first frames
    [Fact]
    public void WithoutThePreviousANewServiceIsBlankAtFirst()
    {
        using var a = Service(139.75);
        using var b = Service(139.77);
        a.Start(); b.Start();
        using var scene = new Scene();
        scene.UntilWhole(new GpuLayer(a), a);
        Assert.Empty(scene.Step(new GpuLayer(b)));
    }
}
