using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using VL.Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;
using Built = VL.Globe.Engine.Gpu.GpuTile;

namespace VL.Globe.Engine.Gpu;

// The GPU path's bookkeeping (docs/DESIGN-GPU-VECTOR.md), owned by the Globe node: which vector tiles
// the shown globe tiles need, their buckets built on worker threads and uploaded a few a frame, and
// each frame's draw list for VectorRenderer - layer by layer in style order, tile by tile.
/// <summary>A layer the GPU draws, in the Input's order: a style's vector tiles, or a raster tile layer at its opacity.</summary>
// Previous: what a FeatureLayer or Geometry drew before its content changed, drawn instead of Vector until every tile
// Vector needs is built - a highlight wired to Pick changed with the cursor and blanked for some frames each time
// (2026-12-25), as VectorTiles keeps its old style until the new one has loaded
internal readonly record struct GpuLayer(VectorTileService? Vector, GlobeTileSource? Raster = null, float Opacity = 1, HillshadePaint? Hillshade = null, GlobeTerrain? Shade = null,
    IReadOnlyList<GpuLayer>? Middle = null, VectorTileService? Previous = null);

internal sealed class GpuVectorTiles : IDisposable
{
    public readonly Entity Entity;
    readonly VectorRenderer _renderer = new();

    sealed class Entry
    {
        // built and uploaded on a worker (4g step 4): the buffers come made
        public Task<(Built? built, VectorBucket? bucket, bool complete, string[] missing)>? Job;
        public Built? Built;
        public string[] Missing = Array.Empty<string>();   // the tile was not here: built again once it is
        public bool Incomplete;   // built while some of it (a label's glyph range) was on its way: built again once it is
        public bool Fetched;   // asked for with fetch (a wanted globe tile) at least once
        public int LastUsed;
    }

    sealed class StyleInfo
    {
        public required MapStyleDocument Document;
        public required List<GpuStyleLayer> Layers;                         // style order
        public required Dictionary<string, List<GpuStyleLayer>> BySource;   // vector sources only; no symbol layers
        public required Dictionary<string, List<GpuStyleLayer>> SymbolsBySource;   // their symbol layers, built apart
        public string? BackgroundSource;                                   // whose tiles carry the background grid
        public Texture? Atlas;                                             // the labels' glyphs on the GPU (AtlasTexture)
        public Texture? Images;                                            // the icons on the GPU
        public bool HasSymbols, HasIcons;                                  // set by Analyse
    }

    // keyed by Scale too: 0 the tile's fills, lines and circles; 1, 2, 4... its symbols, laid out at that
    // overscale (GL JS lays symbols out again past the source's maxzoom: spacing in the shown pixels)
    readonly Dictionary<(VectorTileService service, string source, TileKey key, int scale), Entry> _entries = new();
    readonly Dictionary<VectorTileService, StyleInfo> _styles = new();
    // the raster layers' textures and fades, by source (ROADMAP 6c): kept a while after a layer leaves the
    // Input, so switching it off and on does not fetch again
    readonly Dictionary<GlobeTileSource, RasterTiles> _rasters = new(ReferenceEqualityComparer.Instance);
    const int KeepRasterFrames = 600;
    /// <summary>Seconds a raster layer's finer image takes to fade in over the one it replaces (the Globe's Fade Duration).</summary>
    public double RasterFade = 0.3;
    /// <summary>The terrain every ground item is raised by this frame (ROADMAP 0.2); null: the sphere.</summary>
    public TerrainTiles? Terrain;
    /// <summary>The DEM tile a square's ground is drawn with: the one the globe's opaque tile under it was built with. Null: the terrain's own choice.</summary>
    // One source for both: the GPU switched to a finer DEM at once while the opaque tiles were rebuilt a few a
    // frame, and a raster layer cross-fading out drew finer squares over a coarser opaque tile - for those frames
    // the opaque tile stood above the map and dark stripes crossed it while zooming out (the user, 2026-11-28).
    public Func<TileKey, DemTile?>? DemOf;
    /// <summary>Under terrain, the globe tile drawn under a square - itself, or the coarser one it lies in. Null: the square.</summary>
    // A raster square is drawn on THAT tile's grid, clipped to the square: zooming out, the finer squares fading out
    // (0.3 s) had grids twice as dense as the coarser opaque tile under them, and where the coarse grid's straight
    // cells stood above the finer one - in every valley - the opaque tile hid the map (the user's GIF, 2026-11-28:
    // dark blotches for 5 frames a zoom step).
    public Func<TileKey, TileKey>? GroundOf;
    /// <summary>Under terrain, the DEM of the globe tile a vector tile's cell lies in; null: none (the finest DEM at the cell).</summary>
    public Func<TileKey, (DemTile? Dem, int GroundZoom)>? DemOfCell;
    DemAtlas? _dem;
    bool _builtOnTerrain;
    // a vector tile's edges under terrain at most 1/64 of it: half the ground's cells where a 512-px tile is drawn
    // on squares one level finer (64 cells each), Mapbox's EXTENT/64 for its elevated lines
    // E1 (docs/REVIEW-TERRAIN.md section 4): VLGLOBE_TERRAIN_CELLS overrides it, for the experiment only
    internal static readonly int TerrainCells = int.TryParse(Environment.GetEnvironmentVariable("VLGLOBE_TERRAIN_CELLS"), out var cells) && cells > 0 ? cells : 64;
    // the ground grids under terrain: 64 cells, a cell a DEM pixel (TileGeometry.TerrainSegments)
    readonly Dictionary<TileKey, (Built built, int lastUsed)> _terrainGrids = new();
    /// <summary>Requests a raster layer has running at once (the Globe's Max Requests In Flight).</summary>
    public int RasterMaxRequests = 6;
    /// <summary>The raster layers' requests not yet answered, made, and the bytes arrived: the Globe's outputs.</summary>
    public (int loading, int requests, long bytes) RasterCounts
        => (_rasters.Values.Sum(r => r.Loading), _rasters.Values.Sum(r => r.Requests), _rasters.Values.Sum(r => r.Bytes));
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly VectorRenderer.Frame[] _frames = { new(), new() };
    // the background grids, by tile: no data in them, built at once on this thread
    readonly Dictionary<TileKey, (Built built, int lastUsed)> _backgrounds = new();
    // (Uploads were limited to 8 MB a frame here; since 4g step 4 the workers make the buffers.)
    // Kept to come back to: zooming in and out again rebuilt what had just been seen (the user,
    // 2026-11-22: "每次zoom in zoom out都会重新加载"). The log showed why - 760-900 MB in use tilted over
    // Tokyo against a 768 MB budget, so every tile not drawn this frame went at once, oldest first;
    // and 160 entries (a tile and its labels are two) were ~80 tiles. GL JS keeps a source's tiles of
    // about five zoom levels of the screen. Kept now: 1.5 GB (an 8 GB card here; a 4 GB one still
    // has room), 800 entries, and nothing dropped for its age alone before 30 s.
    const int KeepFrames = 1800, KeepTiles = 800;
    // kept by bytes, the least recently used out
    const long GpuBudget = 1536L << 20;
    int _frame, _built, _tilesBuilt, _running;
    long _gpuBytes;
    double _buildMs;

    // where this frame's Update went (ms): finish+upload, tiles+jobs, resolve, backgrounds, draw list,
    // evict - logged by the node when an Update is long (two of 200 and 330 ms on 2026-11-21, all here)
    readonly System.Diagnostics.Stopwatch _timer = new();
    readonly double[] _ms = new double[8];
    // the draw list's slowest layer this frame, and whether the item list had to grow (a reallocation
    // of a large-object-heap array, which can wait for a background GC)
    string _slowLayer = "";
    double _slowLayerMs;
    int _itemsGrewFrom = -1, _itemsGrewTo;
    double _lapAt;
    void Lap(int stage) { double t = _timer.Elapsed.TotalMilliseconds; if (stage == 0) _lapAt = 0; _ms[stage] += t - _lapAt; _lapAt = t; }
    /// <summary>The last Update's stages, ms, in Breakdown's order (finish+upload, tiles+jobs, resolve, backgrounds, atlases, symbol layers, other layers, evict).</summary>
    internal ReadOnlySpan<double> StageMs => _ms;
    public string Breakdown => $"finish+upload {_ms[0]:F0}, tiles+jobs {_ms[1]:F0}, resolve {_ms[2]:F0}, backgrounds {_ms[3]:F0}, atlases {_ms[4]:F0}, symbol layers {_ms[5]:F0}, other layers {_ms[6]:F0}" +
        $" (slowest {_slowLayer} {_slowLayerMs:F0}{(_itemsGrewFrom >= 0 ? $", items grew {_itemsGrewFrom} -> {_itemsGrewTo}" : "")}), evict {_ms[7]:F0}";

    /// <summary>Bytes uploaded in this frame's Update, and buckets: for the node's measurements.</summary>
    public long UploadedBytes { get; private set; }
    public int Uploads { get; private set; }

    // MapLibre's workers: half the cores, at most 6 (maplibre-gl's default workerCount), as threads of
    // their own below normal priority - on the thread pool at normal priority, ProcessorCount - 2 of
    // them, the builds competed with vvvv's main thread for the cores
    static class Workers
    {
        public static readonly int Count = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
        static readonly BlockingCollection<Action> Queue = new();

        static Workers()
        {
            for (int i = 0; i < Count; i++)
                new Thread(() => { foreach (var job in Queue.GetConsumingEnumerable()) job(); })
                { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = $"VL.Globe vector tiles {i}" }.Start();
        }

        public static Task<T> Run<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Add(() =>
            {
                try { done.SetResult(work()); }
                catch (Exception e) { done.SetException(e); }
            });
            return done.Task;
        }
    }

    public GpuVectorTiles()
    {
        Entity = new Entity("Globe vector tiles")
        {
            new EntityRendererComponent { Renderer = _renderer, RenderStage = DrawerRenderStage.Transparent },
        };
    }

    public string Error => _renderer.Error;
    /// <summary>The height in pixels of the view the layers were last drawn into; 0 before the first draw.</summary>
    public float ViewHeight => _renderer.ViewHeight;
    /// <summary>Which light the last draw lit the buildings by, and what it found of the scene's lights (ROADMAP 6b).</summary>
    public string LightInfo => _renderer.LightInfo;
    /// <summary>The renderer's Draw timings since the last call; resets them.</summary>
    public string TakeDrawStats() => _renderer.TakeStats();
    internal VectorRenderer.DrawTiming LastDraw => _renderer.Last;

    // What a lenient style left out since the last call, each once: GlobeNode logs it. A layer dropped
    // while a tile was built took the user's city names away and left no line in the log (2026-11-23).
    readonly HashSet<string> _skipsSeen = new();
    string _lastGaps = "";
    readonly List<string> _newSkips = new();
    void CollectSkips(MapStyleDocument doc)
    {
        foreach (var s in doc.Skipped) if (_skipsSeen.Add(s)) _newSkips.Add(s);
    }

    /// <summary>The style's skipped or dropped parts seen first since the last call.</summary>
    public IReadOnlyList<string> TakeNewSkips()
    {
        if (_newSkips.Count == 0) return Array.Empty<string>();
        var list = _newSkips.ToArray();
        _newSkips.Clear();
        return list;
    }
    public int TilesBuilt => _tilesBuilt;
    /// <summary>Tiles being built now; with <see cref="Frame"/>, for drawing a view offscreen in a test.</summary>
    internal int Building => _running;

    // the services every needed tile of which was built in the last Update: a layer's Previous may go then
    readonly HashSet<VectorTileService> _whole = new();
    internal bool IsWhole(VectorTileService service) => _whole.Contains(service);
    internal VectorRenderer.Frame? Frame => _renderer.Current;
    /// <summary>The light of Globe's Environment pin, for the buildings.</summary>
    internal GlobeLight? EnvironmentLight { set => _renderer.EnvironmentLight = value; }

    // counted as they change, not summed every frame
    public string Status => (_styles.Count == 0 ? "" :
        $"GPU vectors: {_tilesBuilt} tiles built ({_buildMs:F0} ms each on {Workers.Count} workers), " +
        $"{_running} building, {_gpuBytes >> 20} MB, {_renderer.ItemsDrawn} draws" +
        (_renderer.Error.Length > 0 ? " - " + _renderer.Error : ""))
        + (_rasters.Count == 0 ? "" : (_styles.Count == 0 ? "" : "; ") + "GPU rasters: " + string.Join(", ", _rasters.Values.Select(r =>
            $"{r.Loaded} loaded, {r.Loading} loading" + (r.LastError.Length > 0 ? " - last error: " + r.LastError : ""))));

    // shown: the globe tiles whose area is drawn; wanted: those that fetch vector tiles; zoom: the
    // camera's, MapLibre's (512-px tiles), at which the zoom-dependent paint is evaluated
    public void Update(GraphicsDevice device, IReadOnlyCollection<TileKey> shown, IReadOnlySet<TileKey> wanted,
        IReadOnlyList<VectorTileService> services, float radius, D3? eye, double zoom, int frame, double cameraToCenter = 1)
        => Update(device, shown, wanted, services.Select(s => new GpuLayer(s)).ToList(), radius, eye, zoom, frame, cameraToCenter);

    // input: the Input's layers, in order - each drawn over the ones before it, raster or vector (ROADMAP 6c)
    public void Update(GraphicsDevice device, IReadOnlyCollection<TileKey> shown, IReadOnlySet<TileKey> wanted,
        IReadOnlyList<GpuLayer> input, float radius, D3? eye, double zoom, int frame, double cameraToCenter = 1)
    {
        _frame = frame;
        _timer.Restart();
        Array.Clear(_ms);
        _slowLayer = ""; _slowLayerMs = 0; _itemsGrewFrom = -1;
        // two frames, reused in turn: the draw list of a globe view is thousands of items (~140 bytes
        // each), a new list every frame was large-object-heap garbage - gen-2 collections, and an
        // allocation that waited ~200 ms for one in the background (2026-11-21: Updates of 200-330 ms
        // with 2 ms of counted GC pause, every one in a second with a gen-2 collection). Draw runs
        // after Update on the same thread, so the other frame is free here.
        // terrain on or off: every vector tile again, cut to the ground's cells or not (VectorBucket's terrainCells)
        if ((Terrain is not null) != _builtOnTerrain)
        {
            _builtOnTerrain = Terrain is not null;
            foreach (var k in _entries.Keys.ToList()) Drop(k);
        }
        var result = _frames[_frame & 1];
        int itemsCapacity = result.Items.Capacity;
        result.Items.Clear();
        result.Labels.Clear();
        result.Atlases.Clear();
        result.CameraToCenter = (float)cameraToCenter;
        result.Radius = radius;
        result.Eye = eye;
        UploadedBytes = 0; Uploads = 0;
        foreach (var e in _entries.Values) Finish(e);
        Lap(0);

        // ROADMAP 4f step 3: the fog's reach, in globe radii. A tilted view drew the tiles a little way off
        // a level coarser than the camera's zoom, and a vector source's tile one level down is another
        // map: OpenMapTiles' z13 buildings are merged and without heights, so Liberty's 3D buildings
        // ended in a straight line across the screen 6 km off (the user over Tokyo, 2026-11-22,
        // #13.82/35.69555/139.75982/-9.9/57.3). Up to where the fog is whole the camera's own zoom is
        // kept. The reach goes with the eye's height, as the tiles' size does, so the tiles it adds are
        // about as many at every height. It was the fog's end; the fog is off (VectorRenderer.Fog), the
        // reach stays - past it the buildings still end (a fade there is ROADMAP 4f's next step).
        var eyeUnit = eye is { } ev ? (ev * (1.0 / radius)).ToVector3() : default;
        // The eye's height above the GROUND under it (REVIEW-TERRAIN section 12): above sea level, a view over the Alps
        // reached 2-3 km too far and loaded finer tiles there for nothing. VLGLOBE_LINE_CENTRE=0: above sea level, as before.
        double groundM = 0;
        if (eye is { } eg && Terrain is { } floorTerrain && VectorRenderer.LinesAtCentreDefault)
            groundM = floorTerrain.Pyramid.HeightAt(Math.Atan2(eg.X, eg.Z) * 180 / Math.PI, Math.Asin(Math.Clamp(eg.Y / eg.Length, -1, 1)) * 180 / Math.PI, 22)
                * floorTerrain.Source.Exaggeration;
        double reach = eye is { } er ? FloorReach * Math.Max(er.Length - radius - groundM / GlobeCoordinates.EarthRadius * radius, 1e-12) / radius : 0;
        bool InReach(TileKey g) => reach > 0 && TileSelector.DistanceToTile(g, eyeUnit) < reach;
        // the buildings fade out over the reach's last part, so they do not end in a line - off
        result.ExtrusionFade = BuildingFade && reach > 0 ? new Vector2((float)(FadeFrom * reach * radius), (float)(reach * radius)) : default;

        Matrix WorldOf(Built tile) => Matrix.Scaling(radius) * Matrix.Translation(TileGeometry.Translation(tile.Bucket.Centre, radius, eye));
        // the raster layers' squares nearest first: their requests go in this order
        List<TileKey>? nearest = null;
        var servicesDone = new HashSet<VectorTileService>();
        _whole.Clear();
        foreach (var gpuLayer in input)
        {
            if (gpuLayer.Hillshade is { } hillshade)
            {
                nearest ??= eye is null ? shown.ToList() : shown.OrderBy(g => TileSelector.DistanceToTile(g, eyeUnit)).ToList();
                if (gpuLayer.Shade is { } shade && ShadeTiles(shade, nearest) is { } shadeTiles) AddHillshade(hillshade, shadeTiles, nearest);
                continue;
            }
            if (gpuLayer.Raster is { } rasterSource)
            {
                nearest ??= eye is null ? shown.ToList() : shown.OrderBy(g => TileSelector.DistanceToTile(g, eyeUnit)).ToList();
                AddRaster(rasterSource, gpuLayer.Opacity, nearest);
                continue;
            }
            if (gpuLayer.Vector is not { } current || !servicesDone.Add(current)) continue;
            int itemsBefore = result.Items.Count, labelsBefore = result.Labels.Count;
            bool whole = AddVector(current);
            if (whole) _whole.Add(current);
            else if (gpuLayer.Previous is { } previous && previous.Document is not null && servicesDone.Add(previous))
            {
                // the new content's tiles were asked for above; until they are all here the old content is drawn
                result.Items.RemoveRange(itemsBefore, result.Items.Count - itemsBefore);
                result.Labels.RemoveRange(0, result.Labels.Count - labelsBefore);   // a layer's labels go in at the front
                AddVector(previous);
            }

          // one style's layers into the draw list; true when every tile they need was built (none stood in for)
          bool AddVector(VectorTileService service)
          {
            var info = Analyse(service);
            if (info is null) return false;
            bool allBuilt = true;
            var doc = info.Document;
            CollectSkips(doc);
            var draws = new Dictionary<string, List<(Built built, Vector4 clip)>>();
            var symbolDraws = new Dictionary<string, List<(Built built, Vector4 clip)>>();
            var backgroundDraws = new List<(Built built, Vector4 clip)>();
            foreach (var (sourceId, layers) in info.BySource)
            {
                // a vector source's tiles, or a GeoJSON source cut into tiles as GL JS does (geojson-vt,
                // maxzoom 18, 512 px): the same key choice for both
                var source = doc.Sources[sourceId];
                var (minZoom, maxZoom, tileSize) = source switch
                {
                    VectorSource v => (v.MinZoom, v.MaxZoom, v.TileSize),
                    GeoJsonSource => (0, 18, 512),
                    _ => (-1, -1, -1),
                };
                if (minZoom < 0) continue;
                // the vector tile each shown globe tile needs, the globe tiles each serves, and the
                // overscale its symbols are laid out at (the finest any of them is shown at)
                var needed = new Dictionary<TileKey, List<TileKey>>();
                var scales = new Dictionary<TileKey, int>();
                // ROADMAP 4f step 3: inside the fog's reach no tile coarser than the camera's own zoom
                int floor = Math.Min(maxZoom, (int)Math.Floor(zoom + Math.Log2(512.0 / tileSize)));
                // served: the squares a vector tile draws, each a globe tile or, split for the floor, a
                // part of one; a square fetches when its globe tile is wanted
                var fetching = new HashSet<TileKey>();
                void Need(TileKey vk, TileKey square, TileKey g)
                {
                    if (!needed.TryGetValue(vk, out var served)) needed[vk] = served = new List<TileKey>();
                    served.Add(square);
                    if (wanted.Contains(g)) fetching.Add(square);
                    scales[vk] = Math.Max(scales.GetValueOrDefault(vk, 1), Overscale(tileSize, vk, g));
                }
                foreach (var g in shown)
                    foreach (var vk in VectorKeys(minZoom, maxZoom, tileSize, g, InReach(g) ? floor : -1))
                    {
                        // a part of g at the floor: only where it is itself in reach - g's own tile draws the rest
                        if (vk.Zoom > g.Zoom && !InReach(vk) && VectorKey(minZoom, maxZoom, tileSize, g) is { } coarse) Need(coarse, vk, g);
                        else Need(vk, vk.Zoom > g.Zoom ? vk : g, g);
                    }
                var symbolLayers = info.SymbolsBySource.GetValueOrDefault(sourceId);
                // the tiles wanted globe tiles need build first
                foreach (var (vk, served) in needed.OrderByDescending(n => n.Value.Any(fetching.Contains)))
                {
                    if (layers.Count > 0) Schedule(vk, served, 0, layers);
                    if (symbolLayers != null) Schedule(vk, served, scales[vk], symbolLayers);
                }

                void Schedule(TileKey vk, List<TileKey> served, int scale, List<GpuStyleLayer> built)
                {
                    var e = Ensure(service, sourceId, vk, scale);
                    // not built, or built without a glyph range that has come since
                    if ((e.Built is null || e.Incomplete && e.Missing.Any(service.IsHere)) && e.Job is null && _running < Workers.Count)
                    {
                        bool fetch = served.Any(fetching.Contains);
                        bool retry = e.Built != null || e.Missing.Length == 0 || e.Missing.Any(service.IsHere) || (fetch && !e.Fetched);
                        if (retry)
                        {
                            e.Fetched |= fetch;
                            e.Job = Workers.Run(() =>
                            {
                                var missing = new List<string>();
                                var bucket = VectorBucketBuilder.Build(doc, source, built, false, vk, fetch, missing, out bool complete,
                                    overscale: Math.Max(1, scale), terrainCells: Terrain is null ? 0 : TerrainCells);
                                // the buffers made here, not in Update: 5-8 ms of the frames still missed
                                // (2026-11-23) was a tile's upload. D3D11's device is free-threaded (vvvv's
                                // creation flags: None, logged) and Stride's buffer creation touches only the
                                // device, its resource list under a lock (read in Stride 4.2.1's source)
                                Built? made = bucket is null || _disposed ? null : GpuTile.Upload(device, bucket);
                                return (made, bucket, complete, missing.ToArray());
                            });
                            _running++;
                        }
                    }
                }
                Lap(1);
                draws[sourceId] = layers.Count > 0 ? Resolve(service, sourceId, needed) : new List<(Built, Vector4)>();
                if (symbolLayers != null) symbolDraws[sourceId] = ResolveSymbols(service, sourceId, needed, scales);
                allBuilt &= needed.Keys.All(vk => (layers.Count == 0 || _entries[(service, sourceId, vk, 0)].Built != null)
                    && (symbolLayers == null || _entries[(service, sourceId, vk, scales[vk])].Built != null));
                Lap(2);
                // the background is drawn on every needed tile from the first frame, built or not:
                // the style's ground colour, not the globe's dark one, while the data comes
                if (sourceId == info.BackgroundSource)
                {
                    // One grid a shown square, at that square's own zoom - not the vector tile's: overscaled
                    // (MapLibre's demo tiles stop at z6), a z6 grid's cells sagged ~80 m below the sphere,
                    // more than the lift at a low eye, and the globe's own tiles hid the background - a dark
                    // disc round the centre of the view (the user, 2026-11-23). The background needs no data.
                    foreach (var (_, served) in needed)
                        foreach (var square in served)
                            backgroundDraws.Add((Background(device, square), new Vector4(0, 0, 1, 1)));
                    // 2026-11-23, the user: the globe's dark background showed through a style's own ("比如我现在的
                    // 画面", MapLibre's demo tiles at zoom 10), and no offscreen replay showed it. A shown globe
                    // tile no square of the background covers is said in the log, once a change.
                    var covered = new HashSet<TileKey>(needed.Values.SelectMany(v => v));
                    var gaps = shown.Where(g => !covered.Contains(g) && !covered.Any(c => Contains(g, c) || Contains(c, g))).Take(8).ToList();
                    var text = gaps.Count == 0 ? "" : $"{gaps.Count} shown tile(s) without the style's background, e.g. {string.Join(" ", gaps)} (of {shown.Count} shown, {needed.Count} vector tiles)";
                    if (text != _lastGaps) { _lastGaps = text; if (text.Length > 0) _newSkips.Add("background: " + text); }
                }
            }

            Lap(3);
            // the labels' glyphs and the icons: the rows placed since go up in the Draw
            if (info.HasSymbols && (doc.Glyphs != null || doc.LocalGlyphs))
                info.Atlas = AtlasTexture.Refresh(device, info.Atlas, doc.GlyphStore.Atlas, GlyphAtlas.Width, PixelFormat.R8_UNorm, result);
            if (info.HasIcons)
                info.Images = AtlasTexture.Refresh(device, info.Images, doc.SpriteStore.Atlas, ImageAtlas.Width, PixelFormat.R8G8B8A8_UNorm, result);
            Lap(4);
            var ctx = new StyleContext { Zoom = zoom, GlobalState = doc.GlobalState };
            Matrix World(Built tile) => Matrix.Scaling(radius) * Matrix.Translation(TileGeometry.Translation(tile.Bucket.Centre, radius, eye));
            // the Middle slot's layers: before the style's first road, building or label layer (DESIGN-HILLSHADE section 8)
            bool underDone = gpuLayer.Middle is not { Count: > 0 };
            foreach (var layer in info.Layers)
            {
                if (!underDone && IsRoadBuildingOrLabel(layer.Layer)) { AddMiddle(gpuLayer.Middle!); underDone = true; }
                double layerAt = _timer.Elapsed.TotalMilliseconds;
                try { AddToDrawList(layer); }
                finally
                {
                    double ms = _timer.Elapsed.TotalMilliseconds - layerAt;
                    if (ms > _slowLayerMs) { _slowLayerMs = ms; _slowLayer = layer.Layer.Id; }
                    Lap(layer.IsSymbol ? 5 : 6);
                }
            }
            if (!underDone) AddMiddle(gpuLayer.Middle!);

            void AddMiddle(IReadOnlyList<GpuLayer> under)
            {
                nearest ??= eye is null ? shown.ToList() : shown.OrderBy(g => TileSelector.DistanceToTile(g, eyeUnit)).ToList();
                foreach (var u in under)
                {
                    if (u.Hillshade is { } h) { if (u.Shade is { } shade && ShadeTiles(shade, nearest) is { } st) AddHillshade(h, st, nearest); }
                    else if (u.Raster is { } r) AddRaster(r, u.Opacity, nearest);
                }
            }

            void AddToDrawList(GpuStyleLayer layer)
            {
                if (doc.Lenient && doc.IsDropped(layer.Layer.Id)) return;
                if (layer.IsCircle)
                {
                    CirclePaint? circlePaint;
                    try { circlePaint = layer.CircleUniforms(ctx); }
                    catch (StyleUnsupportedException e) when (doc.Lenient) { doc.Drop(layer.Layer.Id, e.Message); return; }
                    if (circlePaint is null || layer.Layer.Source is not { } circleSource || !draws.TryGetValue(circleSource, out var circleDrawn)) return;
                    // as labels: only from tiles drawn whole, each once (the circle shader does not clip)
                    var whole = new Vector4(0, 0, 1, 1);
                    var circled = circleDrawn.Where(d => d.clip == whole).DistinctBy(d => d.built).ToList();
                    VectorDrawList.AddCircleLayer(result.Items, layer, circlePaint, circled, World, linearize: true, cameraToCenter, 1);
                    return;
                }
                if (layer.IsSymbol)
                {
                    SymbolPaint? paint = null, iconPaint = null;
                    try { if (!layer.SymbolUniforms(ctx, out paint)) return; iconPaint = layer.IconUniforms(ctx); }
                    catch (StyleUnsupportedException e) when (doc.Lenient) { doc.Drop(layer.Layer.Id, e.Message); return; }
                    if (info.Atlas is null && info.Images is null || layer.Layer.Source is not { } labelSource || !symbolDraws.TryGetValue(labelSource, out var drawn)) return;
                    // labels only from tiles drawn whole, each once: the symbol shader does not clip, and a
                    // tile standing in for finer ones is drawn once per square - its labels drawn several
                    // times, colliding with themselves. A stand-in shows no labels; the finer tile will.
                    var full = new Vector4(0, 0, 1, 1);
                    var labelled = drawn.Where(d => d.clip == full && d.built.PlacedBuffer != null).DistinctBy(d => d.built).ToList();
                    VectorDrawList.AddSymbolLayer(result.Items, layer, paint!, labelled, World, linearize: true, info.Atlas, cameraToCenter, 1, iconPaint, info.Images);
                    // placed from the top of the style down
                    result.Labels.Insert(0, new LabelPlacement.Layer(layer.Index, labelled.Select(d => (d.built, World(d.built))).ToList(), (float)paint!.Size, servicesDone.Count));
                    return;
                }
                bool visible;
                StyleColor color, outline; double width;
                VectorRenderer.DashDraw? dash = null;
                try { visible = layer.Uniforms(ctx, out color, out width, out outline); }
                catch (StyleUnsupportedException e) when (doc.Lenient) { doc.Drop(layer.Layer.Id, e.Message); return; }
                // a pattern the shader cannot draw (per feature, more than eight numbers): the line solid, and said - as
                // every line was until dashes were drawn (2026-12-23), not the layer left out
                try { if (visible) dash = layer.Dashes(ctx); }
                catch (StyleUnsupportedException e) when (doc.Lenient) { doc.Skip($"{layer.Layer.Id}: {e.Message}, drawn solid"); }
                if (!visible) return;
                List<(Built built, Vector4 clip)>? list = backgroundDraws;
                if (layer.Type != "background" && (layer.Layer.Source is not { } source || !draws.TryGetValue(source, out list))) return;
                VectorDrawList.AddLayer(result.Items, layer, color, width, outline, list, World, linearize: true, halo: _renderer.Ao, haloRadius: _renderer.HaloRadius, dash: dash);
            }
            return allBuilt;
          }
        }
        foreach (var gone in _rasters.Where(kv => _frame - kv.Value.LastUsedFrame > KeepRasterFrames).Select(kv => kv.Key).ToList())
        {
            _rasters[gone].Dispose();
            _rasters.Remove(gone);
        }
        if (result.Items.Capacity > itemsCapacity) (_itemsGrewFrom, _itemsGrewTo) = (itemsCapacity, result.Items.Capacity);
        Lap(6);

        // A raster layer's squares (RasterTiles), each on the globe tile's own grid - the background's, with
        // its pole caps (VectorBucketBuilder.BackgroundBucket) - its image sampled through the rectangle
        // the square is of it, mixed with the image it fades from
        void AddRaster(GlobeTileSource source, float opacity, List<TileKey> squares)
        {
            if (!_rasters.TryGetValue(source, out var raster)) _rasters[source] = raster = new RasterTiles(source);
            var draws = raster.Step(device, squares, _frame, _clock.Elapsed.TotalSeconds, RasterFade, RasterMaxRequests);
            if (opacity <= 0) return;
            var whole = VectorDrawList.Widen(new Vector4(0, 0, 1, 1));
            foreach (var d in draws)
            {
                if (raster.TextureOf(d.Own) is not { } own) continue;
                var other = d.Other is { } o ? raster.TextureOf(o) : null;
                // the grid of the globe tile under the square (GroundOf), clipped to the square; the images' rectangles
                // are of that tile then - an image finer than it is sampled through a rectangle larger than 0..1
                var ground = GroundOf?.Invoke(d.Square) ?? d.Square;
                if (ground.Zoom > d.Square.Zoom || !(ground == d.Square || ground.IsAncestorOf(d.Square))) ground = d.Square;
                var grid = Background(device, ground);
                if (grid.Vertices is null || !grid.ByLayer.TryGetValue(-1, out var ranges)) continue;
                var clip = ground == d.Square ? whole : VectorDrawList.Widen(Rect(ground, d.Square));
                var ownRect = RasterTiles.Rect(d.Own, ground);
                var draw = other is null
                    ? new VectorRenderer.RasterDraw(own, ownRect, own, ownRect, 1, opacity)
                    : new VectorRenderer.RasterDraw(own, ownRect, other, RasterTiles.Rect(d.Other!.Value, ground), d.OwnWeight, opacity);
                var w = WorldOf(grid);
                var centre = grid.Bucket.Centre.ToVector3();
                foreach (var r in ranges)
                    result.Items.Add(new VectorRenderer.Item(grid.Vertices, grid.Indices!, r.Start, r.Count, w, centre, Vector4.One, 0, false, clip,
                        VectorRenderer.Pass.Raster, 1 << ground.Zoom, Geo: grid.Bucket.Geo, BaseVertex: r.BaseVertex, Raster: draw, Key: ground));
            }
        }
        // A hillshade layer (docs/DESIGN-HILLSHADE.md): each globe tile's grid - raised by the globe's terrain if it
        // has one, as every ground layer - shaded in GlobeVector from the DEM of the layer's own Terrain
        void AddHillshade(HillshadePaint paint, TerrainTiles shadeTiles, List<TileKey> squares)
        {
            if (paint.Opacity <= 0) return;
            var basic = paint.Draw();
            var whole = new Vector4(0, 0, 1, 1);   // exactly: translucent, an overlap is a dark seam
            foreach (var square in squares)
            {
                var grid = Background(device, square);
                if (grid.Vertices is null || !grid.ByLayer.TryGetValue(-1, out var ranges)) continue;
                if (shadeTiles.For(square) is not { } dem) continue;
                var draw = basic with { Dem = dem, DemRect = Rect(dem.Key, square) };
                var w = WorldOf(grid);
                var centre = grid.Bucket.Centre.ToVector3();
                foreach (var r in ranges)
                    result.Items.Add(new VectorRenderer.Item(grid.Vertices, grid.Indices!, r.Start, r.Count, w, centre, Vector4.One, 0, false, whole,
                        VectorRenderer.Pass.Raster, 1 << square.Zoom, Geo: grid.Bucket.Geo, BaseVertex: r.BaseVertex, Key: square, Hillshade: draw));
            }
        }
        result.Dem = null;
        result.Ground = null;
        result.DemTables.Clear();
        if (Terrain is { } terrain)
        {
            float exaggeration = terrain.Source.Exaggeration;
            var pyramid = terrain.Pyramid;
            result.Ground = d => pyramid.HeightAt(Math.Atan2(d.X, d.Z) * 180 / Math.PI, Math.Asin(Math.Clamp(d.Y / d.Length(), -1f, 1f)) * 180 / Math.PI, 22) * exaggeration;
            _dem ??= new DemAtlas(device);
            result.Dem = _dem;
            _finestUnder = FinestUnder(shown);
            RaiseOnTerrain(result.Items, terrain, _dem, _frame, DemOf, GroundOf, result.DemTables, DemOfCell, _finestUnder);
        }
        // the hillshades' own DEM tiles into the same atlas, after terrain's: grown on the way, every slice is given again
        if (result.Items.Exists(i => i.Hillshade is { Dem: not null }))
        {
            _dem ??= new DemAtlas(device);
            result.Dem = _dem;
            for (int round = 0; round < 4; round++)
            {
                int capacity = _dem.Capacity;
                for (int i = 0; i < result.Items.Count; i++)
                    if (result.Items[i].Hillshade is { Dem: { } dem } h)
                        result.Items[i] = result.Items[i] with { Hillshade = h with { DemSlice = _dem.SlotOf(dem, _frame) } };
                if (_dem.Capacity == capacity) break;
                if (Terrain is { } again) RaiseOnTerrain(result.Items, again, _dem, _frame, DemOf, GroundOf, result.DemTables, DemOfCell, _finestUnder);
            }
        }
        DropShadeTiles();
        _renderer.Current = result;
        if (_frame % 30 == 0) Evict();
        Lap(7);
    }

    StyleInfo? Analyse(VectorTileService service)
    {
        var doc = service.Document;
        if (doc is null) return null;
        if (_styles.TryGetValue(service, out var info) && ReferenceEquals(info.Document, doc)) return info;
        // a new style: what was built for the old one goes
        foreach (var k in _entries.Keys.Where(k => k.service == service).ToList()) Drop(k);
        var layers = Enumerable.Range(0, doc.Layers.Count).Select(i => GpuStyleLayer.Of(doc, i)).Where(l => l != null).Select(l => l!).ToList();
        var bySource = new Dictionary<string, List<GpuStyleLayer>>();
        var symbolsBySource = new Dictionary<string, List<GpuStyleLayer>>();
        foreach (var l in layers)
            if (l.Type != "background" && l.Layer.Source is { } s && doc.Sources.GetValueOrDefault(s) is VectorSource or GeoJsonSource)
            {
                if (!bySource.TryGetValue(s, out var list)) bySource[s] = list = new List<GpuStyleLayer>();
                if (l.IsSymbol)
                {
                    if (!symbolsBySource.TryGetValue(s, out var symbols)) symbolsBySource[s] = symbols = new List<GpuStyleLayer>();
                    symbols.Add(l);
                }
                else list.Add(l);
            }
        string? background = layers.Any(l => l.Type == "background")
            ? bySource.Keys.FirstOrDefault() ?? doc.Sources.FirstOrDefault(s => s.Value is VectorSource).Key
            : null;
        if (background != null && !bySource.ContainsKey(background)) bySource[background] = new List<GpuStyleLayer>();
        info = new StyleInfo { Document = doc, Layers = layers, BySource = bySource, SymbolsBySource = symbolsBySource, BackgroundSource = background,
            HasSymbols = layers.Any(l => l.IsSymbol), HasIcons = layers.Any(l => l.IconImage != null) };
        _styles[service] = info;
        return info;
    }

    Entry Ensure(VectorTileService service, string source, TileKey key, int scale)
    {
        if (!_entries.TryGetValue((service, source, key, scale), out var e)) _entries[(service, source, key, scale)] = e = new Entry();
        e.LastUsed = _frame;
        return e;
    }

    void Finish(Entry e)
    {
        if (e.Job is not { IsCompleted: true } job) return;
        e.Job = null;
        _running--;
        if (job.IsFaulted) { e.Missing = Array.Empty<string>(); Set(e, Empty(new VectorBucket())); return; }   // not retried in a loop
        var (made, bucket, complete, missing) = job.Result;
        if (bucket is null || made is null)
        {
            if (!complete) { e.Missing = missing; return; }
            Set(e, Empty(new VectorBucket()));   // nothing there
            return;
        }
        _built++;
        _buildMs += (bucket.Ms - _buildMs) / Math.Min(_built, 50);
        e.Incomplete = !complete;
        e.Missing = complete ? Array.Empty<string>() : missing;
        if (made.Vertices is not null) { UploadedBytes += made.Bytes; Uploads++; }
        Set(e, made);
    }

    static Built Empty(VectorBucket b) => GpuTile.Empty(b);

    void Set(Entry e, Built built)
    {
        // a tile built again (a glyph range came) replaces the old one, drawn last frame and no more
        if (e.Built is { } old) { _tilesBuilt--; _gpuBytes -= old.Bytes; old.Dispose(); }
        e.Built = built;
        _tilesBuilt++;
        _gpuBytes += built.Bytes;
    }

    void Drop((VectorTileService, string, TileKey, int) k)
    {
        var e = _entries[k];
        if (e.Built is { } b) { _tilesBuilt--; _gpuBytes -= b.Bytes; b.Dispose(); }
        if (e.Job is { } job)
        {
            _running--;
            // it finishes unseen: its arrays go to the collector, its buffers (made on the worker) are released
            job.ContinueWith(static t => { if (t.IsCompletedSuccessfully) t.Result.built?.Dispose(); }, TaskScheduler.Default);
        }
        _entries.Remove(k);
    }

    // what is drawn for one source: each needed tile that is built, clipped to its square - or to the
    // globe tiles it serves where a finer needed tile lies inside it; a tile not built yet is stood in
    // for by its nearest built ancestor, clipped to the tile's square
    List<(Built, Vector4)> Resolve(VectorTileService service, string source, Dictionary<TileKey, List<TileKey>> needed)
    {
        var list = new List<(Built, Vector4)>();
        var full = new Vector4(0, 0, 1, 1);
        foreach (var (vk, served) in needed)
        {
            var e = _entries[(service, source, vk, 0)];
            if (e.Built is { } built)
            {
                bool finerInside = needed.Keys.Any(o => o.Zoom > vk.Zoom && Contains(vk, o));
                // Under terrain a draw a square, always: each is raised by its own square's DEM and ground mesh, the
                // ones the globe's opaque tile there has. Drawn whole over finer squares, a z14 tile took the DEM of
                // its own square (z12) while the squares under it stood on z16 - on Nob Hill its streets and
                // buildings were tens of metres under the ground or over it (the user, 2026-11-29).
                // (under terrain a draw a square was tried on 2026-11-29: right, and 24 times the vertices - each vector
                // tile now looks its DEM up cell by cell instead, RaiseOnTerrain's table)
                if (!finerInside) list.Add((built, full));
                else foreach (var g in served) list.Add((built, Rect(vk, g)));
                continue;
            }
            // zooming out: finer tiles already built cover it (MapLibre keeps children for this too)
            bool Here(TileKey k) => _entries.TryGetValue((service, source, k, 0), out var c) && c.Built != null;
            bool Covered(TileKey k, int depth) => (k != vk && Here(k)) || (depth > 0 && Children(k).All(c => Covered(c, depth - 1)));
            if (Covered(vk, 2))
            {
                void Add(TileKey k, int depth)
                {
                    if (k != vk && _entries.TryGetValue((service, source, k, 0), out var c) && c.Built is { } cb)
                    {
                        c.LastUsed = _frame;
                        if (!needed.ContainsKey(k)) list.Add((cb, full));   // a needed one draws itself
                        return;
                    }
                    if (depth > 0) foreach (var child in Children(k)) Add(child, depth - 1);
                }
                Add(vk, 2);
                continue;
            }
            for (int z = vk.Zoom - 1; z >= 0; z--)
            {
                var a = new TileKey(z, vk.X >> (vk.Zoom - z), vk.Y >> (vk.Zoom - z));
                if (_entries.TryGetValue((service, source, a, 0), out var ae) && ae.Built is { } ab)
                {
                    ae.LastUsed = _frame;
                    list.Add((ab, Rect(a, vk)));
                    break;
                }
            }
        }
        return list;
    }

    // a needed tile's symbols, drawn whole (labels come only from whole tiles): laid out at its overscale,
    // or - while that layout is built - at the nearest other one already here, so zooming in past the
    // source's maxzoom does not blank the labels
    List<(Built, Vector4)> ResolveSymbols(VectorTileService service, string source, Dictionary<TileKey, List<TileKey>> needed, Dictionary<TileKey, int> scales)
    {
        var list = new List<(Built, Vector4)>();
        var full = new Vector4(0, 0, 1, 1);
        foreach (var vk in needed.Keys)
        {
            int scale = scales[vk];
            Entry? best = _entries.TryGetValue((service, source, vk, scale), out var exact) && exact.Built != null ? exact : null;
            if (best is null)
                for (int step = 1; step <= 5 && best is null; step++)
                    foreach (int other in new[] { scale >> step, scale << step })
                        if (other >= 1 && _entries.TryGetValue((service, source, vk, other), out var near) && near.Built != null) { best = near; break; }
            if (best?.Built is { } built) { best.LastUsed = _frame; list.Add((built, full)); }
        }
        return list;
    }

    // GL JS's overscaling: how many times its own size the vector tile vk is shown at in globe tile g
    // (the ideal zoom past the source's maxzoom)
    internal static int Overscale(int tileSize, TileKey vk, TileKey g)
    {
        int ideal = Math.Max(0, (int)Math.Floor(g.Zoom - 1 + Math.Log2(512.0 / tileSize)));
        return ideal > vk.Zoom ? 1 << Math.Min(ideal - vk.Zoom, 8) : 1;
    }

    // GL JS's choice: the floored zoom for the source's tile size (a 256-px globe tile at zoom z is
    // MapLibre's zoom z - 1), clamped to the source's range; overscaled beyond its maxzoom
    // Where the Middle slot is in a vector style: before the first layer of roads, buildings or labels - Mapbox's bottom slot,
    // "Above polygons (land, landuse, water, etc.)". By type (labels, 3D buildings) and by the source layers of the
    // schemas in use: OpenMapTiles (transportation, building), Shortbread (streets..., buildings), Mapbox (road,
    // building), Protomaps (roads, buildings). VersaTiles' rule, after the leading fills, stops at Liberty's
    // park_outline (index 3) and the land fills after it hid the hillshade (probe, Hong Kong, 2026-12-17).
    internal static bool IsRoadBuildingOrLabel(MapStyleDocument.Layer layer)
        => layer.Type is "symbol" or "fill-extrusion"
           || layer.SourceLayer is { } s && (s is "transportation" or "building" or "road" or "roads" or "buildings"
                                             || s.StartsWith("street", StringComparison.Ordinal));

    internal static TileKey? VectorKey(VectorSource source, TileKey g) => VectorKey(source.MinZoom, source.MaxZoom, source.TileSize, g);

    internal static TileKey? VectorKey(int minZoom, int maxZoom, int tileSize, TileKey g)
    {
        int ideal = Math.Max(0, (int)Math.Floor(g.Zoom - 1 + Math.Log2(512.0 / tileSize)));
        if (ideal < minZoom) return null;
        int z = Math.Min(Math.Min(ideal, maxZoom), g.Zoom);
        return new TileKey(z, g.X >> (g.Zoom - z), g.Y >> (g.Zoom - z));
    }

    // The vector tiles one globe tile g draws: GL JS's choice (VectorKey), or, where that is coarser than
    // floor (the camera's own zoom near the eye; -1 for none), the tile at floor holding g, or the
    // tiles at floor inside g when g is coarser still - at most MaxFloorSplit levels below it.
    internal const int MaxFloorSplit = 3;
    /// <summary>How far the camera's zoom is kept for vector tiles, in eye heights (39 z14 tiles tilted over Tokyo).</summary>
    internal const double FloorReach = 5;
    /// <summary>Where in the reach the buildings begin to fade out.</summary>
    internal const double FadeFrom = 0.6;
    /// <summary>The 3D buildings faded out towards the vector floor's reach (Mapbox's fill-extrusion-cutoff-fade-range).</summary>
    // off: the user, 2026-11-22 night, of the fade seen tilted - "建筑物渐变消失的那一层也不要，因为还是太怪了"
    // (as the fog before it). Kept, unused: the buildings end where the reach ends again.
    public bool BuildingFade = false;
    internal static IEnumerable<TileKey> VectorKeys(int minZoom, int maxZoom, int tileSize, TileKey g, int floor)
    {
        if (VectorKey(minZoom, maxZoom, tileSize, g) is not { } vk) yield break;
        if (floor <= vk.Zoom || floor < minZoom) { yield return vk; yield break; }
        if (floor <= g.Zoom) { yield return new TileKey(floor, g.X >> (g.Zoom - floor), g.Y >> (g.Zoom - floor)); yield break; }
        int z = Math.Min(floor, g.Zoom + MaxFloorSplit), n = 1 << (z - g.Zoom);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                yield return new TileKey(z, g.X * n + x, g.Y * n + y);
    }

    static TileKey[] Children(TileKey k) => new[]
    {
        new TileKey(k.Zoom + 1, k.X * 2, k.Y * 2), new TileKey(k.Zoom + 1, k.X * 2 + 1, k.Y * 2),
        new TileKey(k.Zoom + 1, k.X * 2, k.Y * 2 + 1), new TileKey(k.Zoom + 1, k.X * 2 + 1, k.Y * 2 + 1),
    };

    Built Background(GraphicsDevice device, TileKey key)
    {
        var store = Terrain is null ? _backgrounds : _terrainGrids;
        if (store.TryGetValue(key, out var b)) { store[key] = (b.built, _frame); return b.built; }
        // under terrain exactly the opaque tile's cells (TileGeometry.TerrainSegmentsFor): the same DEM samples, the same surface
        var bucket = VectorBucketBuilder.BackgroundBucket(key, minCells: Terrain is null ? 8 : TileGeometry.TerrainSegmentsFor(key.Zoom), exact: Terrain is not null);
        var built = GpuTile.Upload(device, bucket);
        store[key] = (built, _frame);
        return built;
    }

    // Terrain (ROADMAP 0.2, algorithm B): every ground item gets the DEM tile of the globe square it is clipped
    // to - the one the globe's opaque tile there is built with (TerrainTiles.For) - and where its bucket's uv lie
    // in that DEM tile. Labels and circles are not raised yet (step 2).
    internal static void RaiseOnTerrain(List<VectorRenderer.Item> items, TerrainTiles terrain, DemAtlas atlas, int frame, Func<TileKey, DemTile?>? demOf = null,
        Func<TileKey, TileKey>? groundOf = null, List<VectorRenderer.DemCells>? tables = null, Func<TileKey, (DemTile? Dem, int GroundZoom)>? demOfCell = null,
        IReadOnlyDictionary<TileKey, int>? finestUnder = null)
    {
        tables?.Clear();
        var tableOf = new Dictionary<TileKey, int>();
        float exaggeration = terrain.Source.Exaggeration;
        int capacity = atlas.Capacity;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Pass is VectorRenderer.Pass.Text or VectorRenderer.Pass.Circle)
            {
                // labels and circles (step 2.2): a whole vector tile, its anchors raised in GlobeSymbol / GlobeCircle by the
                // DEM tile that covers it - the one under its first square, L - 2 of a square a level finer than the tile
                var first = it.Key.Child(0);
                if ((demOf is null ? terrain.For(first) : demOf(first)) is not { } covering) continue;
                int at = atlas.SlotOf(covering, frame);
                if (at < 0) continue;
                items[i] = it with { DemRect = new Vector4(covering.Key.X, covering.Key.Y, 1 << covering.Key.Zoom, at), DemInfo = new Vector4(at, exaggeration, 0, 0) };
                continue;
            }
            // a vector tile (not a raster layer's square): its DEM table, one a tile a frame
            if (it.Raster is null && it.Hillshade is null && tables is not null && !(it.Key.Zoom == 0 && it.Key.X == 0 && it.Key.Y == 0 && it.Tiles != 1))
            {
                if (!tableOf.TryGetValue(it.Key, out int t))
                {
                    var cells = DemTableOf(it.Key, terrain, atlas, frame, demOfCell, finestUnder);
                    t = cells is { } c ? tables.Count : -1;
                    if (cells is { } c2) tables.Add(c2);
                    tableOf[it.Key] = t;
                }
                if (t >= 0)
                {
                    items[i] = it with { DemTable = t, DemInfo = new Vector4(0, exaggeration, 0, 0) };
                    continue;
                }
            }
            var square = SquareOf(it.Key, it.Clip);
            if ((demOf is null ? terrain.For(square) : demOf(square)) is not { } dem) continue;
            int slot = atlas.SlotOf(dem, frame);
            if (slot < 0) continue;
            // the globe tile whose opaque mesh is under the square: the draw follows that mesh's cells (GlobeVector.sdsl GroundHeight)
            var ground = groundOf?.Invoke(square) ?? square;
            items[i] = it with
            {
                DemRect = Rect(dem.Key, it.Key),
                DemInfo = new Vector4(slot, exaggeration, SkirtMetres(square), TileGeometry.TerrainSegmentsFor(ground.Zoom)),
                GroundRect = Rect(it.Key, ground),
            };
        }
        // the atlas grew on the way: its new texture holds only what is queued from here, so every item's slice once more
        // (with the tables too: called without them, the items kept their table index into the tables built before the
        // atlas grew, whose slices the new texture no longer holds)
        if (atlas.Capacity != capacity) RaiseOnTerrain(items, terrain, atlas, frame, demOf, groundOf, tables, demOfCell, finestUnder);
    }

    // A vector tile's cells, at least two levels finer than it (as finer as the DEM goes) and as fine as the finest
    // globe tile shown inside it (finestUnder), at most MaxTableLevels: each the DEM tile the globe's tile there
    // stands on - a shown or stand-in tile the cell lies in (demOf), or for a cell still holding finer globe tiles
    // the finest DEM at the cell. Null when no cell has a DEM yet.
    // Each cell also says how fine the ground mesh is across it - the opaque tile's 64 cells, scaled to the cell: the
    // shader puts every vertex on that mesh (GroundHeight), as the raster layers and the background lie on it.
    // As fine as the globe tiles (2026-12-19): a z14 tile overscaled at street level stands over z17-z18 globe tiles,
    // each on the DEM two levels above it; a table of z16 cells gave each cell one DEM for several of them, and in
    // Hong Kong the roads lay under the opaque mesh - hidden, their names over bare ground (the user).
    internal const int MaxTableLevels = 6;
    static VectorRenderer.DemCells? DemTableOf(TileKey tile, TerrainTiles terrain, DemAtlas atlas, int frame, Func<TileKey, (DemTile? Dem, int GroundZoom)>? demOf,
        IReadOnlyDictionary<TileKey, int>? finestUnder = null)
    {
        int levels = Math.Clamp(terrain.MaxKey - tile.Zoom, 0, 2);
        if (finestUnder is not null && finestUnder.TryGetValue(tile, out int finest)) levels = Math.Clamp(finest - tile.Zoom, levels, MaxTableLevels);
        int n = 1 << levels;
        var table = new VectorRenderer.DemCells(n);
        bool any = false;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                var cell = new TileKey(tile.Zoom + levels, (tile.X << levels) + x, (tile.Y << levels) + y);
                var (under, groundZoom) = demOf is null ? (null, -1) : demOf(cell);
                var dem = under ?? terrain.Pyramid.Best(cell);
                float slot = -1, sub = 0;
                if (dem is not null && dem.Key.Zoom <= cell.Zoom && atlas.SlotOf(dem, frame) is var s && s >= 0)
                {
                    int k = Math.Min(cell.Zoom - dem.Key.Zoom, 10);
                    // the globe tile's zoom: the one the cell lies in, or for finer ones the zoom their DEM is two above
                    if (groundZoom < 0) groundZoom = dem.Key.Zoom + TerrainTiles.LevelsBelow;
                    int mesh = Math.Clamp(6 + groundZoom - cell.Zoom, 0, 13);   // log2 of 64 cells a tile, across this cell
                    slot = s + 1024 * k + 16384 * mesh;
                    sub = (cell.X - (dem.Key.X << k)) + 1024 * (cell.Y - (dem.Key.Y << k));
                    any = true;
                }
                table.Cells[y * n + x] = new Vector2(Math.Max(0, slot), sub);
            }
        return any ? table : null;
    }

    /// <summary>For every tile that holds a shown globe tile, the zoom of the finest one inside it (itself included).</summary>
    internal static Dictionary<TileKey, int> FinestUnder(IEnumerable<TileKey> shown)
    {
        var finest = new Dictionary<TileKey, int>();
        foreach (var k in shown)
            for (var a = k; ; a = a.Parent)
            {
                if (finest.TryGetValue(a, out int z) && z >= k.Zoom) break;   // and so every tile above it
                finest[a] = k.Zoom;
                if (a.Zoom == 0) break;
            }
        return finest;
    }

    /// <summary>The globe square an item of bucket <paramref name="key"/> is clipped to (its Clip, widened a little).</summary>
    internal static TileKey SquareOf(TileKey key, Vector4 clip)
    {
        double width = Math.Max(1e-9, clip.Z - clip.X);
        int levels = Math.Max(0, (int)Math.Round(Math.Log2(1 / width)));
        int n = 1 << levels;
        double cx = (clip.X + clip.Z) / 2, cy = (clip.Y + clip.W) / 2;
        return new TileKey(key.Zoom + levels, key.X * n + Math.Clamp((int)Math.Floor(cx * n), 0, n - 1), key.Y * n + Math.Clamp((int)Math.Floor(cy * n), 0, n - 1));
    }

    // GL JS's getSkirtLength: the tile's metres / 5 ("evaluated by trial & error"), here at most 1500 m
    internal static float SkirtMetres(TileKey square) => (float)Math.Min(1500, 40075016.686 / (1 << Math.Min(square.Zoom, 30)) / 5);

    static bool Contains(TileKey a, TileKey d) => d.Zoom >= a.Zoom && (d.X >> (d.Zoom - a.Zoom)) == a.X && (d.Y >> (d.Zoom - a.Zoom)) == a.Y;

    // d's square in a's, 0..1
    internal static Vector4 Rect(TileKey a, TileKey d)
    {
        double s = Math.Pow(2, d.Zoom - a.Zoom);
        double u0 = d.X / s - a.X, v0 = d.Y / s - a.Y;
        return new Vector4((float)u0, (float)v0, (float)(u0 + 1 / s), (float)(v0 + 1 / s));
    }

    void Evict()
    {
        if (_backgrounds.Count > KeepTiles)
            foreach (var (k, b) in _backgrounds.Where(kv => _frame - kv.Value.lastUsed > KeepFrames).ToList()) { b.built.Dispose(); _backgrounds.Remove(k); }
        foreach (var (k, b) in _terrainGrids.Where(kv => _frame - kv.Value.lastUsed > (Terrain is null ? 0 : KeepFrames)).ToList()) { b.built.Dispose(); _terrainGrids.Remove(k); }
        if (_gpuBytes <= GpuBudget && _entries.Count <= KeepTiles) return;
        // never what this frame draws; the oldest first
        foreach (var (k, e) in _entries.Where(kv => kv.Value.LastUsed < _frame && kv.Value.Job is null).OrderBy(kv => kv.Value.LastUsed).ToList())
        {
            bool stale = _frame - e.LastUsed > KeepFrames && _entries.Count > KeepTiles;
            if (_gpuBytes <= GpuBudget && !stale) break;
            Drop(k);
        }
    }

    volatile bool _disposed;   // a job still running then makes no buffers

    public void Dispose()
    {
        _disposed = true;
        _renderer.Current = null;
        foreach (var k in _entries.Keys.ToList()) Drop(k);
        foreach (var b in _backgrounds.Values) b.built.Dispose();
        _backgrounds.Clear();
        foreach (var r in _rasters.Values) r.Dispose();
        _rasters.Clear();
        foreach (var e in _shades.Values) e.tiles.Dispose();
        _shades.Clear();
    }

    // A hillshade's heights (docs/DESIGN-HILLSHADE.md): the globe's own terrain when the layer names the same source -
    // one set of DEM tiles for both - else a TerrainTiles of the layer's, asked for the shown tiles once a frame and
    // dropped a second after no layer names it. Off (its Terrain node's Enabled): nothing.
    readonly Dictionary<GlobeTerrain, (TerrainTiles tiles, int frame)> _shades = new(ReferenceEqualityComparer.Instance);

    TerrainTiles? ShadeTiles(GlobeTerrain source, List<TileKey> shown)
    {
        if (!source.Enabled) return null;
        if (Terrain is { } own && ReferenceEquals(own.Source, source)) return own;
        if (!_shades.TryGetValue(source, out var e)) e = (new TerrainTiles(source), -1);
        if (e.frame != _frame) { e.tiles.Step(shown, _frame, RasterMaxRequests); e.frame = _frame; }
        _shades[source] = e;
        return e.tiles;
    }

    void DropShadeTiles()
    {
        foreach (var gone in _shades.Where(kv => _frame - kv.Value.frame > 60).Select(kv => kv.Key).ToList())
        {
            _shades[gone].tiles.Dispose();
            _shades.Remove(gone);
        }
    }

    // the finest shown globe tile under each tile, this frame (DemTableOf)
    Dictionary<TileKey, int>? _finestUnder;

    /// <summary>The hillshades' own DEM requests not yet answered (not the globe's terrain's).</summary>
    public int ShadeLoading => _shades.Values.Sum(e => e.tiles.Loading);
}
