using Stride.Core.Mathematics;
using VL.Globe.Tests.MapLibre;
using Xunit.Abstractions;

namespace VL.Globe.Tests.Probes;

// A view the user reported, by its log line: down the middle of the screen, which globe tile and which
// vector tile draw each row, and how far off the ground there is. VLGLOBE_PROBE=1 VLGLOBE_VIEW=#z/lat/lng/b/p
// VLGLOBE_OSM=1: OpenStreetMap's raster tiles instead of the vector style; VLGLOBE_TERRAIN=1: on Mapterhorn's
// terrain (ROADMAP 0.2), VLGLOBE_EXAGGERATION=<x>
public class ViewProbe(ITestOutputHelper output)
{
    [Probe]
    public void RowsOfTheReportedView()
    {
        var hash = Environment.GetEnvironmentVariable("VLGLOBE_VIEW") ?? "#13.82/35.69555/139.75982/-9.9/57.3";
        const double FovY = Math.PI / 4, W = 1265, H = 808;
        var v = new GlobeView { MinHeight = 20, Width = W, Height_px = H, FovY = FovY, TiltByZoomLimit = false };
        v.ProjX = 1 / Math.Tan(FovY / 2) / (W / H); v.ProjY = 1 / Math.Tan(FovY / 2);
        Assert.True(v.TryApplyHash(hash));
        TerrainTiles? terrain = null;
        if (Environment.GetEnvironmentVariable("VLGLOBE_TERRAIN") == "1")
        {
            var source = GlobeTerrain.Mapterhorn();
            source.Enabled = true;
            if (float.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_EXAGGERATION"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)) source.Exaggeration = x;
            terrain = new TerrainTiles(source);
        }
        const double R0 = 6378137;
        List<TileKey> Select()
        {
            var (e, _, _) = v.Pose();
            var (n, f) = v.ClipPlanes();
            var m = v.ViewMatrix() * Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), n, f);
            var t = terrain;
            return new TileSelector
            {
                MaxZoom = 19,
                Relief = t is null ? null : k => t.Pyramid.Best(t.Want(k)) is { } d ? Math.Max(0, d.Max) * 1.1 * t.Source.Exaggeration : 0,
                GroundAt = t is null ? null : (lon, lat) => t.Pyramid.HeightAt(lon, lat, 22) * t.Source.Exaggeration,
            }.Select(e.ToVector3(), new BoundingFrustum(ref m), FovY, H, 1f);
        }
        var tiles = Select();
        output.WriteLine($"first selection: {tiles.Count} tiles");
        if (terrain is not null)
        {
            // the ground first, as Globe does for a GlobeCamera (GlobeNode.FollowTheGround): the eye above it, then the
            // tiles chosen again on it - a reported view is where the user's camera was, above the ground
            for (int f = 0; f < 3000; f++)
            {
                terrain.Step(tiles, f, 6);
                if (terrain.Loading == 0 && tiles.All(k => terrain.For(k)?.Key == terrain.Want(k))) break;
                Thread.Sleep(10);
            }
            double At(D3 d) => terrain.Pyramid.HeightAt(Math.Atan2(d.X, d.Z) * 180 / Math.PI, Math.Asin(d.Y / d.Length) * 180 / Math.PI, 22) * terrain.Source.Exaggeration;
            // the hash's centre on the ground there, as GlobeCamera reads it (MapLibre's centerClampedToGround): the
            // eye above a summit, not above sea level under it (Fuji, 2026-12-19)
            v.GroundAt = (lon, lat) => terrain.Pyramid.HeightAt(lon, lat, 22) * terrain.Source.Exaggeration;
            Assert.True(v.TryApplyHash(hash));
            v.Ground = Math.Max(At(v.Pose().eye), At(GlobeView.Unit(v.Longitude, v.Latitude)));
            v.SetHeight(v.Height);
            tiles = Select();
            output.WriteLine($"on the ground ({v.Ground:F0} m): {tiles.Count} tiles, near {v.ClipPlanes().near * R0:F1} m");
        }
        var (eye, _, _) = v.Pose();
        const double R = 6378137;
        output.WriteLine($"{hash}: eye {(eye.Length - 1) * R:F0} m up, {tiles.Count} tiles, zoom {tiles.Min(t => t.Zoom)}..{tiles.Max(t => t.Zoom)}");
        for (double py = 0; py < H; py += 25)
        {
            if (v.Pick(W / 2, py) is not { } p) { output.WriteLine($"y {py,4}: sky"); continue; }
            double plon = Math.Atan2(p.X, p.Z) * 180 / Math.PI, plat = Math.Asin(p.Y) * 180 / Math.PI;
            double mx = (plon + 180) / 360, my = TileGeometry.MercatorY(plat);
            var t = tiles.FirstOrDefault(k => k.X == (int)(mx * k.TilesPerSide) && k.Y == (int)(my * k.TilesPerSide));
            var vk = GpuVectorTiles.VectorKey(0, 14, 512, t);
            double km = (new D3(p.X, p.Y, p.Z) - eye).Length * R / 1000;
            output.WriteLine($"y {py,4}: {km,7:F2} km, globe z{t.Zoom}, vector z{vk?.Zoom}");
        }

        // the view drawn offscreen by the GPU path as vvvv draws it, on a grey ground, into a .bmp
        using var service = new VectorTileService(Environment.GetEnvironmentVariable("VLGLOBE_STYLE") ?? "https://tiles.openfreemap.org/styles/liberty");
        bool osm = Environment.GetEnvironmentVariable("VLGLOBE_OSM") == "1";
        if (!osm) service.Start();
        var layers = osm
            ? new List<GpuLayer> { new(null, TileSourceFactory.Create("https://tile.openstreetmap.org/{z}/{x}/{y}.png", "© OpenStreetMap contributors", "https://tile.openstreetmap.org/standard"), 1f) }
            : new List<GpuLayer> { new(service) };
        // VLGLOBE_HILLSHADE=1: a hillshade layer over it (docs/DESIGN-HILLSHADE.md), on the terrain's source - or, with no
        // terrain, Mapterhorn of its own on a smooth globe; _METHOD standard|basic|combined|igor, _INTENSITY 0-1, _ANCHOR map|viewport
        if (Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE") == "1")
        {
            var paint = HillshadePaint.Default;
            if (Enum.TryParse<HillshadeMethod>(Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE_METHOD"), true, out var method)) paint = paint with { Method = method };
            if (float.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE_INTENSITY"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var intensity)) paint = paint with { Exaggeration = intensity };
            if (Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE_ANCHOR") == "map") paint = paint with { AnchorViewport = false };
            if (Enum.TryParse<GlobeBlendMode>(Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE_BLEND"), true, out var blend)) paint = paint with { Blend = blend };
            var shade = terrain?.Source ?? GlobeTerrain.Mapterhorn();
            shade.Enabled = true;
            GpuLayer hill = new(null, null, 1f, paint, shade);
            // _UNDER=1: inside the vector style, under its roads (the Middle slot), instead of over it
            if (Environment.GetEnvironmentVariable("VLGLOBE_HILLSHADE_UNDER") == "1" && !osm) layers[0] = layers[0] with { Middle = new[] { hill } };
            else layers.Add(hill);
        }
        using var gpu = new GpuVectorTiles();
        gpu.Terrain = terrain;
        // as GlobeNode.DemOfCell: a vector tile's cell takes the DEM of the globe tile it lies in (the probe's tiles are its globe tiles)
        if (terrain is not null)
        {
            var drawn = tiles.ToHashSet();
            gpu.DemOfCell = cell =>
            {
                for (var a = cell; ; a = a.Parent)
                {
                    if (drawn.Contains(a)) return (terrain.For(a), a.Zoom);
                    if (a.Zoom == 0) return (null, -1);
                }
            };
        }
        var (_, forward, up) = v.Pose();
        double height = eye.Length - 1;
        // VLGLOBE_LINE_CENTRE=1 (D13): the zoom and the labels' distance at the view's centre, as GlobeNode then does
        if (VectorRenderer.LinesAtCentreDefault) height = v.HeightScene;
        double metresPerPixel = height * 2 * Math.Tan(FovY / 2) / H * R;
        double zoom = GlobeView.ZoomOf(metresPerPixel, v.Latitude) - 1;
        var wanted = tiles.ToHashSet();
        var until = DateTime.UtcNow.AddSeconds(240);
        int frame = 0, still = 0, lastBuilt = -1;
        while (DateTime.UtcNow < until && still < 20)
        {
            ++frame;
            terrain?.Step(tiles, frame, 6);
            GpuFixtureRenderer.Locked(() => { gpu.Update(GpuFixtureRenderer.Device, tiles, wanted, layers, 1f, eye, zoom, frame, height); return 0; });
            int progress = gpu.TilesBuilt + (terrain?.Pyramid.Count ?? 0) * 1000 + gpu.RasterCounts.requests * 7;
            bool settled = (osm || service.Document != null) && gpu.Building == 0 && gpu.RasterCounts.loading == 0 && (terrain?.Loading ?? 0) == 0 && gpu.ShadeLoading == 0;
            if (settled && progress == lastBuilt) still++; else still = 0;
            lastBuilt = progress;
            Thread.Sleep(100);
        }
        output.WriteLine($"{gpu.Status} (zoom {zoom:F2})" + (terrain is null ? "" : $"; terrain: {terrain.Pyramid.Count} DEM tiles, {terrain.Requests} requests {terrain.LastError}"));
        // VLGLOBE_CENTROIDS=1 (REVIEW-TERRAIN D5): building vertices whose way to the centroid the two bytes could not carry
        if (global::VL.Globe.Engine.Gpu.CentroidStats.On)
        {
            var (all, clamped, mean, max) = global::VL.Globe.Engine.Gpu.CentroidStats.Take();
            double z14 = 40075016.686 * Math.Cos(v.Latitude * Math.PI / 180) / 16384;
            output.WriteLine($"CENTROIDS {all} building vertices, {clamped} clamped ({100.0 * clamped / Math.Max(1, all):F2} %), short by {mean * z14:F0} m mean, {max * z14:F0} m max (a z14 tile)");
        }
        if (terrain is not null && v.Pick(W / 2, H / 2) is { } mid)
            output.WriteLine($"ground at the centre: {terrain.Pyramid.HeightAt(Math.Atan2(mid.X, mid.Z) * 180 / Math.PI, Math.Asin(mid.Y) * 180 / Math.PI, 16):F0} m");
        foreach (var g in gpu.Frame!.Items.GroupBy(i => (i.Pass, z: (int)Math.Log2(i.Tiles))).OrderBy(g => g.Key.Pass).ThenBy(g => g.Key.z))
            output.WriteLine($"  {g.Key.Pass,-16} z{g.Key.z}: {g.Count()} items, {g.Sum(i => (long)i.Count)} indices" + (terrain is null ? "" : $", {g.Count(i => i.DemInfo.Y == 0)} not raised"));
        // VLGLOBE_LABELDEM=lat,lon;lat,lon: the height a point label there is raised by (the DEM its vector tile's labels
        // take, GpuVectorTiles.RaiseOnTerrain) beside the ground's at each DEM zoom (2026-12-19, the Peak's names under the ground)
        if (terrain is not null && Environment.GetEnvironmentVariable("VLGLOBE_LABELDEM") is { } places)
            foreach (var place in places.Split(';'))
            {
                var ll = place.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                double mx = (ll[1] + 180) / 360, my = TileGeometry.MercatorY(ll[0]);
                var vt = new TileKey(14, (int)(mx * (1 << 14)), (int)(my * (1 << 14)));
                var covering = terrain.For(vt.Child(0));
                var heights = string.Join(", ", Enumerable.Range(11, 7).Select(z => $"z{z} {terrain.Pyramid.HeightAt(ll[1], ll[0], z):F0}"));
                output.WriteLine($"LABELDEM {place}: labels on DEM {covering?.Key} -> {(covering is null ? 0 : terrain.Pyramid.HeightAt(covering.Key, mx * (1 << covering.Key.Zoom) - covering.Key.X, my * (1 << covering.Key.Zoom) - covering.Key.Y)):F0} m; ground {heights}");
            }
        if (terrain is not null && Environment.GetEnvironmentVariable("VLGLOBE_DUMP") == "1")
            foreach (var it in gpu.Frame!.Items.Where(i => i.Pass != VectorRenderer.Pass.Text && i.Pass != VectorRenderer.Pass.Circle))
            {
                var sq = GpuVectorTiles.SquareOf(it.Key, it.Clip);
                if (sq.Zoom < 18) continue;
                var dem = terrain.For(sq);
                output.WriteLine($"DUMP {it.Pass} key {it.Key} square {sq} slot {it.DemInfo.X} dem {dem?.Key} demRect {it.DemRect} ground {it.GroundRect} cells {it.DemInfo.W}");
            }
        var viewRotation = GlobeView.ViewRotation(forward, up);
        var projection = Matrix.PerspectiveFovRH((float)FovY, (float)(W / H), (float)Math.Min(height * 0.01, v.ClipPlanes().near), 10f);   // above the ground, not only the sphere
        foreach (var i in gpu.Frame!.Items.Where(i => i.Pass == VectorRenderer.Pass.ExtrusionColor))
            output.WriteLine($"  extrusion z{Math.Log2(i.Tiles)} clip {i.Clip} {i.Count} indices");
        output.WriteLine($"light: {Sun()?.ToString() ?? "default"}");
        // VLGLOBE_TIME=1: the GPU's time for this view, each part switched off in turn (a frame drawn and read back, the
        // best of 8 after 2 warm-ups; the readback alone subtracted) - the user's 17 fps standing still, 2026-11-29
        if (Environment.GetEnvironmentVariable("VLGLOBE_TIME") == "1")
        {
            int tw = int.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_TIME_W"), out var ww) ? ww : (int)W;
            int th = int.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_TIME_H"), out var hh) ? hh : (int)H;
            var tproj = Matrix.PerspectiveFovRH((float)FovY, (float)tw / th, (float)Math.Min(height * 0.01, v.ClipPlanes().near), 10f);
            var all = gpu.Frame!.Items.ToList();
            double Time(string name, Func<VectorRenderer.Item, bool> keep, global::Stride.Graphics.MultisampleCount ms, VectorRenderer.SceneLight? light, bool depth = false)
            {
                gpu.Frame!.Items.Clear(); gpu.Frame.Items.AddRange(all.Where(keep));
                var best = double.MaxValue;
                for (int k = 0; k < 10; k++)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    GpuFixtureRenderer.RenderGlobe(gpu.Frame!, viewRotation, tproj, tw, th, false, depth ? tiles : null, ms, light, terrain);
                    if (k >= 2) best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                }
                gpu.Frame!.Items.Clear(); gpu.Frame.Items.AddRange(all);
                output.WriteLine($"TIME {name,-34} {best,7:F1} ms");
                return best;
            }
            var X4 = global::Stride.Graphics.MultisampleCount.X4; var X1 = global::Stride.Graphics.MultisampleCount.None;
            var sun = Sun() ?? new VectorRenderer.SceneLight(SunPosition.Direction(new DateTime(2026, 11, 29, 4, 0, 0, DateTimeKind.Utc)), Vector3.One, 0.5f, Shadows: true);
            output.WriteLine($"TIME {tw}x{th}, {all.Count} items, {all.Sum(i => (long)i.Count)} indices, extrusion {all.Where(i => i.Pass is VectorRenderer.Pass.ExtrusionColor).Sum(i => (long)i.Count)}");
            foreach (var g in all.GroupBy(i => i.Pass)) output.WriteLine($"TIME   {g.Key,-15} {g.Count(),5} items {g.Sum(i => (long)i.Count),10} indices");
            foreach (var g in all.GroupBy(i => (i.Pass, i.IsLine, z: (int)Math.Log2(i.Tiles), cells: i.DemInfo.W)).OrderByDescending(g => g.Sum(i => (long)i.Count)).Take(12))
                output.WriteLine($"TIME     {g.Key,-40} {g.Count(),5} items {g.Sum(i => (long)i.Count),10} indices, largest {g.Max(i => i.Count)}");
            var same = all.GroupBy(i => (i.Indices, i.Start, i.Pass)).ToList();
            output.WriteLine($"TIME same range drawn more than once: {same.Count(g => g.Count() > 1)} of {same.Count} ranges; indices {all.Sum(i => (long)i.Count)} drawn, {same.Sum(g => (long)g.First().Count)} distinct; most {same.Max(g => g.Count())} times");
            foreach (var g in same.Where(g => g.Count() > 1).OrderByDescending(g => (long)g.First().Count * g.Count()).Take(5))
                output.WriteLine($"TIME   {g.Key.Pass} z{Math.Log2(g.First().Tiles)} {g.First().Count} indices x {g.Count()}, clips {string.Join(" ", g.Take(4).Select(i => i.Clip))}");
            Time("nothing (readback)", _ => false, X4, null, depth: false);
            Time("globe tiles' depth only (CPU meshes too)", _ => false, X4, null, depth: true);
            Time("all, MSAA4, sun + shadows", _ => true, X4, sun);
            Time("all, MSAA4, sun, no shadows", _ => true, X4, sun with { Shadows = false });
            Time("all, MSAA4, no light", _ => true, X4, null);
            Time("all, no MSAA, sun + shadows", _ => true, X1, sun);
            Time("no buildings, MSAA4, sun + shadows", i => i.Pass is not (VectorRenderer.Pass.ExtrusionColor or VectorRenderer.Pass.ExtrusionDepth), X4, sun);
            Time("no labels, MSAA4, sun + shadows", i => i.Pass is not (VectorRenderer.Pass.Text or VectorRenderer.Pass.Circle), X4, sun);
            Time("buildings only, MSAA4, sun + shadows", i => i.Pass is VectorRenderer.Pass.ExtrusionColor or VectorRenderer.Pass.ExtrusionDepth, X4, sun);
        }
        // VLGLOBE_HEIGHTS=1: how far fills and lines lie from the ground mesh, read from the GPU (GpuFixtureRenderer.MeasureHeights,
        // docs/REVIEW-TERRAIN.md section 4): pixels buried / floating by more than 0.5, 2 and 10 m
        if (Environment.GetEnvironmentVariable("VLGLOBE_HEIGHTS") == "1")
        {
            var metres = new[] { 0.5, 2, 10 };
            foreach (var (name, pick) in new (string, Func<VectorRenderer.Item, bool>)[]
            {
                ("fills", i => i.Pass == VectorRenderer.Pass.Triangles && !i.IsLine && i.Raster is null && i.Hillshade is null && i.Halo == 0),
                ("lines", i => i.Pass == VectorRenderer.Pass.Triangles && i.IsLine),
                ("outlines", i => i.Pass == VectorRenderer.Pass.LineList),
            })
            {
                var (covered, buried, floating) = GpuFixtureRenderer.MeasureHeights(gpu.Frame!, pick, viewRotation, projection, (int)W, (int)H, tiles, terrain, metres, Path.Combine(Path.GetTempPath(), $"vlglobe-heights-{name}.bmp"));
                if (GpuFixtureRenderer.MaskWritten is { } m) { Bmp(m.file, m.rgba, (int)W, (int)H); GpuFixtureRenderer.MaskWritten = null; }
                string Share(int n) => covered == 0 ? "-" : $"{n} ({100.0 * n / covered:F1}%)";
                output.WriteLine($"HEIGHTS {name,-8} {gpu.Frame!.Items.Count(pick),5} items {covered,8} px; buried >0.5/2/10 m: {string.Join(" ", buried.Select(Share))}; floating: {string.Join(" ", floating.Select(Share))}");
            }
        }
        // VLGLOBE_HEIGHTS=2: the same from straight above (GpuFixtureRenderer.MeasureHeightsFromAbove) - no ridge hides a road
        // there; a square round the view's centre on the ground, VLGLOBE_HEIGHTS_SIDE metres wide (default twice the distance
        // from the eye to it, at least 500 m), the frame built for the user's view
        if (Environment.GetEnvironmentVariable("VLGLOBE_HEIGHTS") == "2")
        {
            var metres = new[] { 0.5, 2, 10 };
            double side = double.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_HEIGHTS_SIDE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sd) ? sd : Math.Max(500, 2 * v.Height);
            float metresPerUnit = (float)(R0 / gpu.Frame!.Radius);
            var radial = GlobeView.Unit(v.Longitude, v.Latitude);
            var point = radial * (gpu.Frame.Radius * (1 + v.CenterElevation / R0)) - gpu.Frame.Eye!.Value;
            output.WriteLine($"HEIGHTS from above: {side:F0} m round {v.Latitude:F5}, {v.Longitude:F5} ({v.CenterElevation:F0} m)");
            foreach (var (name, pick) in new (string, Func<VectorRenderer.Item, bool>)[]
            {
                ("fills", i => i.Pass == VectorRenderer.Pass.Triangles && !i.IsLine && i.Raster is null && i.Hillshade is null && i.Halo == 0),
                ("lines", i => i.Pass == VectorRenderer.Pass.Triangles && i.IsLine),
            })
            {
                var (covered, buried, floating) = GpuFixtureRenderer.MeasureHeightsFromAbove(gpu.Frame!, pick, point.ToVector3(), radial.ToVector3(),
                    (float)(side / metresPerUnit), metresPerUnit, Above, tiles, terrain, metres, Path.Combine(Path.GetTempPath(), $"vlglobe-above-{name}.bmp"));
                if (GpuFixtureRenderer.MaskWritten is { } m) { Bmp(m.file, m.rgba, Above, Above); GpuFixtureRenderer.MaskWritten = null; }
                string Share(int n) => covered == 0 ? "-" : $"{n} ({100.0 * n / covered:F1}%)";
                output.WriteLine($"HEIGHTS above {name,-6} {covered,8} px; buried >0.5/2/10 m: {string.Join(" ", buried.Select(Share))}; floating: {string.Join(" ", floating.Select(Share))}");
            }
        }
        foreach (bool fog in new[] { false, true })
        {
            var px = GpuFixtureRenderer.RenderGlobe(gpu.Frame!, viewRotation, projection, (int)W, (int)H, fog, Environment.GetEnvironmentVariable("VLGLOBE_NODEPTH") == "1" ? null : tiles,
                Environment.GetEnvironmentVariable("VLGLOBE_MSAA") == "4" ? global::Stride.Graphics.MultisampleCount.X4 : global::Stride.Graphics.MultisampleCount.None, Sun(), terrain);
            var file = Path.Combine(Path.GetTempPath(), $"vlglobe-view{(fog ? "-fog" : "")}.bmp");
            Bmp(file, px, (int)W, (int)H);
            output.WriteLine("wrote " + file);
        }
    }

    // VLGLOBE_SUN=2026-11-24T01:00Z: SunLight at that moment, white, intensity 1, shadows on
    static VectorRenderer.SceneLight? Sun() =>
        Environment.GetEnvironmentVariable("VLGLOBE_SUN") is { Length: > 0 } s
            ? new VectorRenderer.SceneLight(SunPosition.Direction(DateTime.Parse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal)), Vector3.One, 0.5f, Shadows: true)
            : null;

    // the top-down measure's square, pixels: the ground pass's pull grows with a pixel's size
    const int Above = 4096;

    static void Bmp(string file, byte[] rgba, int w, int h)
    {
        using var s = new BinaryWriter(File.Create(file));
        int size = 54 + w * h * 4;
        s.Write((byte)'B'); s.Write((byte)'M'); s.Write(size); s.Write(0); s.Write(54);
        s.Write(40); s.Write(w); s.Write(-h); s.Write((short)1); s.Write((short)32); s.Write(0); s.Write(w * h * 4); s.Write(2835); s.Write(2835); s.Write(0); s.Write(0);
        for (int i = 0; i < rgba.Length; i += 4) { s.Write(rgba[i + 2]); s.Write(rgba[i + 1]); s.Write(rgba[i]); s.Write((byte)255); }
    }
}
