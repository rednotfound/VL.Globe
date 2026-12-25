using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BruTile;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Graphics.GeometricPrimitives;
using Stride.Extensions;   // ToMeshDraw
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Microsoft.Extensions.Logging;
using VL.Core;
using VL.Core.Import;
using Buffer = Stride.Graphics.Buffer;
using NetTopologySuite.Geometries;
using SkiaSharp;

namespace VL.Globe;

// The /// text is the tooltip. The reasoning lives in these comments.
//
// The engine the lab could not be (vl-overworld ACT-IV-LAB experiments 5-7): every frame it reads
// the camera, asks TileSelector which tiles the view earns and builds the sphere's surface from them,
// a few a frame (DrawSet: the nearest built ancestor stands in, never a tile over its own ancestor).
// The tiles are the globe's shape, depth and Background colour only; every layer of the Input - OSM's
// tiles too - is drawn on them by the GPU, in order (ROADMAP 6c). A process node because it owns GPU
// buffers, textures, HTTP requests and caches; a static method would rebuild all of them sixty times a second.
//
// Threading: requests run on the thread pool; the tiles' entities are added or removed in Update, on
// vvvv's main thread, a few per frame.
//
// Enabled defaults to off, as everywhere in this family: opening a document runs it, and whoever
// opened it has not agreed to fetch anything yet. Off draws nothing and requests nothing.
//
// In parts: GlobeNode.Tiles.cs, .Show.cs (drawing and fades), .Background.cs, .Perf.cs.

/// <summary>Map tiles on a globe: fetches only the tiles the camera can see, at the zoom its distance earns.</summary>
/// <remarks>
/// Put Entity into the scene. Camera is the camera entity you render with (OrbitCamera's output).
/// On by default, as vvvv's windows are; its layers decide what is fetched. The credits are drawn bottom right.
/// </remarks>
[ProcessNode(Name = "Globe", Category = "Globe")]
public sealed partial class GlobeNode : IDisposable
{

    readonly NodeContext _context;
    readonly ILogger _logger;
    string _status = "off", _lastLogged = "", _lastError = "";
    int _failedCount;
    readonly Entity _root = new("Globe");
    readonly Dictionary<TileKey, Slot> _loaded = new();
    readonly HashSet<TileKey> _failed = new();
    readonly HashSet<TileKey> _shown = new();
    // this frame's wanted tiles: only they fetch vector tiles; an ancestor shown while they load draws
    // what is already here (on 2026-11-21 stand-ins fetched 118 tiles, 31 MB, for one street-level
    // view: low-zoom vector tiles reach 1.3 MB)
    HashSet<TileKey> _wantedSet = new();
    GraphicsDevice? _device;
    bool _deviceLogged;

    // ROADMAP 4g step 4: may tile buffers be made on the workers? D3D11's device is free-threaded unless
    // created SingleThreaded - which Stride never sets itself, the host decides (read from Stride
    // 4.2.1's source, 2026-11-23). So the flags vvvv's device has, read once, by reflection (no SharpDX reference)
    static string DeviceDescription(GraphicsDevice device)
    {
        try
        {
            var native = SharpDXInterop.GetNativeDevice(device);
            var flags = native?.GetType().GetProperty("CreationFlags")?.GetValue(native);
            return $"{GraphicsDevice.Platform} {device.Features.CurrentProfile}, creation flags {flags ?? "unknown"}";
        }
        catch (Exception e) { return $"{GraphicsDevice.Platform}, flags not read: {e.Message}"; }
    }
    int _frame;
    float _radius = 1f;
    Vector3 _lastEye;
    D3? _relativeEye;   // this frame's eye when the camera is camera-relative (GlobeCamera), else null

    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    // VectorTiles drawn by the GPU (docs/DESIGN-GPU-VECTOR.md): their own entity under the root, drawn
    // after the tiles; the camera's zoom (MapLibre's, 512-px tiles) for their zoom-dependent paint
    readonly GpuVectorTiles _gpu = new();
    double _cameraZoom;
    double _centreDistance = 1;   // scene units, the labels' perspective and D13's lines; the eye's height unless VLGLOBE_LINE_CENTRE
    string _gpuError = "";
    readonly NodeWarning _warning;
    int _gpuBuiltLogged = -1;
    double _gpuLoggedAt = -10;
    string _lightInfo = "";

    public GlobeNode(NodeContext nodeContext)
    {
        _context = nodeContext;
        _logger = nodeContext.GetLogger();
        _warning = new NodeWarning(nodeContext);
        _root.Transform.Children.Add(_gpu.Entity.Transform);
        // the credits, bottom right over everything (Engine/Tiles/AttributionLayer.cs)
        _skia = new VL.Stride.SkiaRenderer(nodeContext) { Layer = _attributionLayer, Space = VL.Skia.CommonSpace.PixelTopLeft };
        _root.Transform.Children.Add(new Entity("Globe attribution")
        {
            new VL.Stride.Rendering.EntityRendererComponent { Renderer = _skia, RenderStage = VL.Stride.Rendering.DrawerRenderStage.AfterScene },
        }.Transform);
    }

    // Background stays Color4, not Color4? with a blue default: as Color4? the link from GlobeWindow's own
    // Background pin into it was dropped in silence (2026-11-24; the decompiled GlobeWindow_P.Update passed
    // null) - the patched definition would need its pin retyped. Transparent: no tiles, the layers alone.

    // The height tiles are chosen for: the pin when set; else the view the globe was last drawn into (its
    // renderer reads the viewport at draw time - one frame late, as a camera's aspect ratio in Stride and
    // CesiumJS's drawing buffer height); before the first draw the GlobeCamera's window, else 1080.
    string _heightFrom = "";
    float ScreenHeight(float pin, Entity? camera)
    {
        var (height, from) = PickScreenHeight(pin, _gpu.ViewHeight, camera?.Get<GlobeCameraFrame>()?.View?.Height_px ?? 0);
        if (from != _heightFrom) { _heightFrom = from; _logger.LogInformation("Globe: screen height {Height} px, from {From}", height, from); }
        return height;
    }

    internal static (float height, string from) PickScreenHeight(float pin, float drawn, double camera)
        => pin > 0 ? (pin, "the Screen Height pin")
         : drawn > 0 ? (drawn, "the view it is drawn in")
         : camera > 0 ? ((float)camera, "the camera's window")
         : (1080f, "the default (not drawn yet)");

    readonly AttributionLayer _attributionLayer = new();
    readonly VL.Stride.SkiaRenderer _skia;
    string _attribution = "";

    // Every enabled layer's credit, the imagery's first; the same string while they do not change (VL
    // compares by identity)
    string Attribution(GlobeLayer? input, GlobeTerrain? terrain)
    {
        var joined = AttributionOf(input, terrain);
        if (joined != _attribution) _attribution = joined;
        return _attribution;
    }

    // one list, then joined: a hillshade on the globe's own terrain credits the same source, once (joined in two steps
    // the line read "© Mapterhorn | © Mapterhorn", seen in vvvv 2026-12-17)
    // The GPU's layers in the Input's order. A layer in the Middle slot goes into the nearest vector style under it, before
    // that style's first road, building or label (docs/DESIGN-HILLSHADE.md section 8); with no vector style under it, it
    // draws where it stands.
    internal static List<GpuLayer> GpuLayersOf(IEnumerable<GlobeLayer> layers)
    {
        var result = new List<GpuLayer>();
        foreach (var l in layers)
        {
            if (l is not { Enabled: true } || l.Vector is null && l.Raster is null && !l.IsShading) continue;
            var gpu = new GpuLayer(l.Vector, l.Raster, l.Opacity, l.Hillshade, l.Shade, Previous: l.PreviousVector);
            int below = l.Slot == LayerSlot.Middle && l.Vector is null ? result.FindLastIndex(g => g.Vector is not null) : -1;
            if (below >= 0)
                result[below] = result[below] with { Middle = (result[below].Middle ?? Array.Empty<GpuLayer>()).Append(gpu).ToList() };
            else result.Add(gpu);
        }
        return result;
    }

    internal static string AttributionOf(GlobeLayer? input, GlobeTerrain? terrain = null)
        => AttributionLayer.Join((input?.Leaves().Select(l => l.Raster is { } r ? r.Attribution : l.Vector is { } v ? v.Attribution : l.Attribution)
            ?? Enumerable.Empty<string?>()).Append(terrain?.Attribution));

    /// <param name="input">What to draw on the surface: a layer from OpenStreetMap, XyzTiles, VectorTiles, FeatureLayer or Geometry, or several from Group.</param>
    /// <param name="terrain">The heights the surface is raised by, from Terrain. Unconnected: a smooth sphere.</param>
    /// <param name="environment">The light, from SunLight or DirectionalLight: the buildings and the scene's models are lit by it. Unconnected or off: a DirectionalLight at its defaults.</param>
    /// <param name="camera">The camera entity the scene is rendered with.</param>
    /// <param name="radius">The globe's radius in scene units.</param>
    /// <param name="background">The globe's colour under its layers, also while off. Transparent (unconnected): no globe, the layers alone - GlobeWindow gives a dark blue.</param>
    /// <param name="screenHeight">The height of the view in pixels. 0: the height of the view the globe is drawn in.</param>
    /// <param name="maxZoom">The finest zoom ever requested.</param>
    /// <param name="screenSpaceError">Refine while a tile pixel would cover more screen pixels than this. 1.41 shows tiles at 0.71-1.41x, as MapLibre and Cesium do.</param>
    /// <param name="maxRequestsInFlight">Requests running at once, per tile layer.</param>
    /// <param name="fadeDuration">Seconds a tile layer's finer tile takes to fade in over the one it replaces. 0: at once.</param>
    /// <param name="enabled">Off: nothing is drawn or requested - the globe shows its Background colour.</param>
    /// <param name="tilesVisible">Tiles of the globe drawn this frame.</param>
    /// <param name="tilesLoading">The tile layers' requests not yet answered.</param>
    /// <param name="requestsSent">The tile layers' requests made.</param>
    /// <param name="bytesReceived">Bytes of the tile layers' images arrived, from the network or the disk cache.</param>
    /// <param name="attribution">Every layer's credit, joined by " | ". Drawn bottom right of the view while Enabled.</param>
    /// <param name="success">False when the globe cannot draw: no graphics device, or the GPU failed.</param>
    /// <param name="errorMessage">What failed; empty when nothing did. What is drawn and loading is in vvvv's log.</param>
    [return: Pin(Name = "Entity")]
    public Entity Update(
        out int tilesVisible, out int tilesLoading, out int requestsSent, out long bytesReceived, out string attribution, out bool success, out string errorMessage,
        // vvvv's order (2026-11-23, the user: "vvvv gamma的节点有自己的要求和传统的"): the main inputs first,
        // configuration between, Enabled last - as 237 of the 289 patched nodes with an Enabled pin in
        // vvvv 7.4's packs, and the Gray Book's "Main input left".
        GlobeLayer? input = null, GlobeTerrain? terrain = null, GlobeLight? environment = null, Entity? camera = null, float radius = 1f, Color4 background = default,
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] float screenHeight = 0f, int maxZoom = 19, float screenSpaceError = 1.41f, int maxRequestsInFlight = 6, float fadeDuration = 0.3f,
        // On, as SceneWindow's and Skia's Renderer's Enabled are (the user, 2026-11-23: off, nobody can tell
        // whether the window is working). What is fetched is each layer's matter; help patches still ship
        // with a toggle wired and off (Normalize-HelpPatches), so browsing help fetches nothing.
        bool enabled = true)
    {
        double updateStart = _clock.Elapsed.TotalMilliseconds;
        _stages.Clear();
        _gcPauseAtStart = GC.GetTotalPauseDuration();
        _gen0AtStart = GC.CollectionCount(0); _gen2AtStart = GC.CollectionCount(2);
        // the frame that just ended, taken apart if it missed its vsync (ROADMAP 4g step 4)
        if (_lastUpdateAt >= 0 && _anatomy.Explain(updateStart - _lastUpdateAt, updateStart, _gcPauseAtStart, _gen0AtStart, _gen2AtStart, _gpu.LastDraw) is { } slow)
            _logger.LogInformation("Globe frame: {Frame}", slow);
        // One Input (docs/DESIGN-NODES.md): its layers in order, each a GPU layer drawn over the ones before
        // it - tile layers, vector tiles, shapes (ROADMAP 6c). The globe under them is its Background colour.
        var layers = ShapesOnTheGpu(input?.Leaves().ToList() ?? new List<GlobeLayer>());
        SetEnvironment(environment);
        try
        {
            var activeTerrain = enabled && terrain is { Enabled: true } ? terrain : null;
            var entity = UpdateCore(out tilesVisible, out tilesLoading, out requestsSent, out bytesReceived, out _, out _,
                camera, enabled, radius, background, maxZoom, screenSpaceError, maxRequestsInFlight, ScreenHeight(screenHeight, camera), fadeDuration, layers, activeTerrain);
            // an error is what stops the globe drawing; what is loading, off or unconnected is not (VL.Mapsui's rule)
            string error = !enabled ? ""
                : _device is null ? "no Stride graphics device"
                : _gpu.Error;
            Outcome.Set(_warning.Show(error), out success, out errorMessage);
            attribution = Attribution(input, activeTerrain);
            _attributionLayer.Text = enabled ? attribution : "";
            return entity;
        }
        finally { Measure(updateStart); }
    }

    // Every FeatureLayer, Geometry and Graticule is a layer of its own drawn by the GPU (GeometryStyle), with
    // or without VectorTiles in the Input - as MapLibre's and deck.gl's GeoJSON layers, and Cesium's
    // primitives (Cesium drapes imagery only). They were draped into the tiles' images by Skia unless a
    // VectorTiles layer came before them; the user, 2026-11-24: "有vectorTiles和没有都应该统一的画法 ...
    // 肯定是要作为独立的layer存在". Each made again only when the layer's content changes; services of layers
    // gone are disposed. Raster layers are GPU layers too since ROADMAP 6c: all in the Input's order.
    // A change of content keeps the old service drawn until the new one's tiles are all built (GpuLayer.Previous): a
    // highlight wired to Pick blanked for some frames each time the cursor moved to another feature (2026-12-25)
    readonly Dictionary<GlobeLayer, (long signature, GlobeLayer gpu)> _gpuShapes = new(ReferenceEqualityComparer.Instance);

    List<GlobeLayer> ShapesOnTheGpu(List<GlobeLayer> layers)
    {
        var seen = new HashSet<GlobeLayer>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                if (l.Raster is not null || l.Vector is not null || l.Geometries.Count == 0) continue;
                seen.Add(l);
                long signature = l.Signature();
                if (!_gpuShapes.TryGetValue(l, out var entry) || entry.signature != signature)
                {
                    var old = entry.gpu;
                    // the one drawn stays: the last whole content (changes in quick succession drop those never shown)
                    Engine.VectorTiles.VectorTileService? previous = null;
                    if (old?.Vector is { } was && _gpu.IsWhole(was)) { old.PreviousVector?.Dispose(); previous = was; }
                    else { old?.Vector?.Dispose(); previous = old?.PreviousVector; }
                    var service = new Engine.VectorTiles.VectorTileService("shapes:" + l.Name,
                        System.Text.Encoding.UTF8.GetBytes(Engine.Styling.GeometryStyle.Json(l.Geometries, l.Style, l.Looks)))
                    { Images = IconImages(l.Style), LocalGlyphs = true };
                    service.Start();
                    entry = (signature, new GlobeLayer { Name = l.Name, Vector = service, PreviousVector = previous });
                    _gpuShapes[l] = entry;
                }
                else if (entry.gpu.PreviousVector is { } shown && entry.gpu.Vector is { } now && _gpu.IsWhole(now))
                {
                    shown.Dispose();
                    entry.gpu.PreviousVector = null;
                }
                layers[i] = entry.gpu;
            }
        foreach (var gone in _gpuShapes.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _gpuShapes[gone].gpu.Vector?.Dispose();
            _gpuShapes[gone].gpu.PreviousVector?.Dispose();
            _gpuShapes.Remove(gone);
        }
        return layers;
    }

    // IconStyle's picture as the style's image (GL JS's addImage), read here on the thread that has it; null without one
    internal static IReadOnlyDictionary<string, Engine.Symbols.StyleImage>? IconImages(GlobeVectorStyle style)
        => (style.ByGeometry?.Point?.Icon ?? style.Icon)?.Image is { } picture && Engine.Symbols.SpriteStore.FromPicture(Engine.Styling.GeometryStyle.IconName, picture) is { } image
            ? new Dictionary<string, Engine.Symbols.StyleImage> { [image.Name] = image }
            : null;

    Entity UpdateCore(
        out int tilesVisible, out int tilesLoading, out int requestsSent, out long bytesReceived, out string attribution, out string status,
        Entity? camera, bool enabled, float radius, Color4 background,
        int maxZoom, float screenSpaceError, int maxRequestsInFlight, float screenHeight, float fadeDuration,
        IEnumerable<GlobeLayer>? layers, GlobeTerrain? terrain = null)
    {
        _frame++;
        double fade = Math.Max(0, fadeDuration);
        attribution = "";
        status = "";

        _device ??= GetDevice();
        if (_device is not null && !_deviceLogged) { _deviceLogged = true; _logger.LogInformation("Globe device: {Device}", DeviceDescription(_device)); }

        if (Math.Abs(radius - _radius) > 0 && radius > 0)
        {
            _radius = radius;
            foreach (var s in _loaded.Values) s.Entity.Transform.Scale = new Vector3(radius);
        }

        // the tiles are wanted while there is a layer to draw on them
        bool hasLayers = layers is not null && layers.Any(l => l is { Enabled: true } && l.HasContent);
        // connected and switched on, but nothing come yet (a style still loading): not "nothing to draw"
        bool layersComing = !hasLayers && layers is not null && layers.Any(l => l is { Enabled: true } && (l.Vector is not null || l.Raster is not null));
        var wanted = enabled && hasLayers && camera is not null && _device is not null
            ? Select(camera, Math.Clamp(maxZoom, 0, 22), screenSpaceError, screenHeight)
            : new List<TileKey>();
        _wantedSet = new HashSet<TileKey>(wanted);
        _maxSlots = CacheSize.For(wanted.Count, 150, _terrainTiles is null ? 5_000 : 200_000, 256L << 20);

        // Status says WHY the globe is empty before it says anything else: every silent failure in
        // this family looked like a working node with nothing to show.
        _status = !enabled ? "off - switch Enabled on to fetch"
            : layersComing ? "layers loading"
            : !hasLayers ? "no layer switched on in Input"
            : camera is null ? "no Camera"
            : _device is null ? "no Stride graphics device (is this patch rendering a Stride scene?)"
            : wanted.Count == 0 ? $"camera sees no tile (camera at {_lastEye.Length() / _radius:F3} radii)"
            : $"{wanted.Count} wanted, zoom {wanted.Min(t => t.Zoom)}..{wanted.Max(t => t.Zoom)}; {_loaded.Count} built"
              + (_failedCount > 0 ? $", {_failedCount} failed - last error: " + _lastError : "")
              + (_gpu.Status.Length > 0 ? "; " + _gpu.Status : "")
              + (_terrainTiles is { } tt ? $"; terrain: {tt.Pyramid.Count} DEM tiles, {tt.Loading} loading, {tt.Requests} requests" + (tt.LastError.Length > 0 ? ", last error " + tt.LastError : "") : "");
        var head = _status.Split(';')[0];
        if (head != _lastLogged) { _logger.LogInformation("Globe: {Status}", _status); _lastLogged = head; }
        // what a cache scan deleted (TileCache's limits, or the default folders'): said once, here, since
        // the scans run on the thread pool and the layers have no logger
        while (TileCacheJanitor.Reports.TryDequeue(out var report)) _logger.LogInformation("Globe cache: {Report}", report);

        // Terrain (ROADMAP 0.2): its tiles asked for and taken in before anything is built on them; the GPU's layers
        // and the globe's opaque tiles are raised by the same TerrainTiles
        if (!ReferenceEquals(_terrainTiles?.Source, terrain))
        {
            _terrainTiles?.Dispose();
            _terrainTiles = terrain is null ? null : new TerrainTiles(terrain);
        }
        _terrainTiles?.Step(wanted, _frame, Math.Max(1, maxRequestsInFlight));
        _gpu.Terrain = _terrainTiles;
        FollowTheGround(camera);
        LogTerrain(wanted);

        // Transparent: no tiles - the layers alone, on the sphere's depth they compute themselves
        bool tiles = background.A > 0;
        if (_device is not null && tiles) Plain(_device, background);   // a new colour goes to every tile
        _created = 0;
        if (wanted.Count > 0 && tiles)
        {
            // nearest first, the coarse fallback before: a tilted view wants a hundred tiles at once, and
            // the ground in front of the camera comes first (MapLibre sorts by distance to the centre)
            foreach (var t in DrawSet.Requests(DrawSet.NearestFirst(wanted, _lastEye, _radius), k => _loaded.ContainsKey(k) || _failed.Contains(k)))
            {
                if (_created++ >= MaxCreatedPerFrame) break;
                try { _loaded[t] = Build(_device!, t, background); }
                catch (Exception e) { _failed.Add(t); _failedCount++; _lastError = $"{t}: {e.GetType().Name} {e.Message}"; }
            }
        }

        // Drawn whenever there is a camera, Enabled or not: it fetches nothing, and a globe that is
        // off reads as a plain sphere rather than as nothing (the user, 2026-11-20).
        // Read here, every frame, not in Select: Select runs only while Enabled, and the background is
        // drawn while off too - left at null it put the sphere around the camera (2026-11-20).
        _relativeEye = camera?.Get<GlobeCameraFrame>()?.Eye;
        ShowBackground(camera is not null ? _device : null, background);
        Stage("select+requests");
        Show(DrawSet.Resolve(tiles ? wanted : new List<TileKey>(), _loaded.ContainsKey, _terrainTiles is null ? DrawSet.MaxChildLevels : 0));
        Remesh();
        Stage("show");
        // Every frame, not on change: with a camera-relative camera each tile sits at (centre - eye),
        // and the eye moved. Subtracted in double, then cast - the whole point of item 1.
        foreach (var t in _shown)
        {
            if (!_loaded.TryGetValue(t, out var s)) continue;
            s.Entity.Transform.Scale = new Vector3(_radius);
            s.Entity.Transform.Position = TileGeometry.Translation(s.Centre, _radius, _relativeEye);
        }
        foreach (var si in _standIns.Values)
        {
            si.Entity.Transform.Scale = new Vector3(_radius);
            si.Entity.Transform.Position = TileGeometry.Translation(si.Centre, _radius, _relativeEye);
        }
        foreach (var w in wanted) if (_loaded.TryGetValue(w, out var s)) s.LastUsed = _frame;
        // The GPU's layers, in the Input's order: vector tiles and raster layers (ROADMAP 6c). They follow the
        // wanted tiles, not the ones shown: the wanted set covers the view at the right zoom even while the
        // globe's tiles are being built.
        var gpuLayers = enabled && layers is not null ? GpuLayersOf(layers) : new List<GpuLayer>();
        bool gpuVectors = gpuLayers.Any(l => l.Vector is not null);
        _gpu.RasterFade = fade;
        _gpu.RasterMaxRequests = Math.Max(1, maxRequestsInFlight);
        // the distance to the view's centre, for the labels' perspective ratio: the eye's height above the ground
        _gpu.DemOf = _terrainTiles is null || !tiles ? null : DemUnder;
        _gpu.GroundOf = _terrainTiles is null || !tiles ? null : GroundUnder;
        _gpu.DemOfCell = _terrainTiles is null || !tiles ? null : DemOfCell;
        if (_device is not null) _gpu.Update(_device, wanted, _wantedSet, gpuLayers, _radius, _relativeEye, _cameraZoom, _frame,
            _centreDistance);
        foreach (var skip in _gpu.TakeNewSkips()) _logger.LogWarning("Globe style: {Skip}", skip);
        Stage("gpu vectors");
        // into the log: the renderer's error once, and how far the building is, once a second at most
        // which light the buildings are drawn with, once per change (ROADMAP 6b): the scene's light is read
        // on the render thread, and nothing else shows whether it was found
        if (gpuVectors && _gpu.LightInfo is var lightInfo && lightInfo != _lightInfo)
        {
            _lightInfo = lightInfo;
            _logger.LogInformation("Globe: buildings lit by {Light}", lightInfo);
        }
        if (_gpu.Error != _gpuError) { _gpuError = _gpu.Error; if (_gpuError.Length > 0) _logger.LogError("Globe: {Error}", _gpuError); }
        if (gpuVectors && _gpu.TilesBuilt != _gpuBuiltLogged && _clock.Elapsed.TotalSeconds - _gpuLoggedAt > 1)
        {
            _gpuBuiltLogged = _gpu.TilesBuilt; _gpuLoggedAt = _clock.Elapsed.TotalSeconds;
            _logger.LogInformation("Globe: {Status} (zoom {Zoom:F2})", _gpu.Status, _cameraZoom);
        }
        Evict();
        Stage("evict");

        tilesVisible = _shown.Count;
        (tilesLoading, requestsSent, bytesReceived) = _gpu.RasterCounts;
        status = _status;
        return _root;
    }

    GraphicsDevice? GetDevice()
    {
        // As VL.Stride's own SkiaTexture does: the game is a service of the app host.
        var game = _context.AppHost.Services.GetService(typeof(VL.Stride.Games.VLGame)) as VL.Stride.Games.VLGame;
        return game?.GraphicsDevice;
    }

    List<TileKey> Select(Entity camera, int maxZoom, float sse, float screenHeight)
    {
        // vvvv's OrbitCamera leaves its entity's transform at identity and drives the camera through
        // CameraComponent's custom view matrix (the Camera node's "Use Custom View Matrix" defaults to
        // true). Reading only the transform put the camera at the globe's centre - "camera sees no
        // tile", found by this node's own Status on its first run. So: the view matrix when the camera
        // uses one, the transform otherwise; the eye is the view's inverse either way.
        //
        // A GlobeCamera renders camera-relative: its view is rotation only and the eye is in its
        // GlobeCameraFrame. Selection stays absolute (put the eye back into the view): culling and the
        // zoom choice tolerate float's 0.4 m, only drawing does not.
        var cc = camera.Get<CameraComponent>();
        camera.Transform.UpdateWorldMatrix();
        var view = cc is { UseCustomViewMatrix: true } ? cc.ViewMatrix : Matrix.Invert(camera.Transform.WorldMatrix);
        var frame = camera.Get<GlobeCameraFrame>();
        if (frame is not null) view = Matrix.Translation(-frame.Eye.ToVector3()) * view;
        _movedThisFrame |= view != _statsView;
        _statsView = view;
        var eye = Matrix.Invert(view).TranslationVector;
        _lastEye = eye;
        var fov = MathUtil.DegreesToRadians(cc?.VerticalFieldOfView ?? 45f);
        // The window's real aspect, from the projection Stride computed for it (as GlobeCamera reads it
        // for the gestures). 16:9 was assumed before: a wider window lost its side tiles to culling.
        var aspect = cc is { UseCustomAspectRatio: true } ? cc.AspectRatio
            : cc is { } c && c.ProjectionMatrix.M11 > 0 && c.ProjectionMatrix.M22 > 0 ? c.ProjectionMatrix.M22 / c.ProjectionMatrix.M11
            : 16f / 9f;
        var near = Math.Max(cc?.NearClipPlane ?? 0.01f, 1e-6f);
        var far = Math.Max(cc?.FarClipPlane ?? 1000f, near * 2);
        var vp = view * Matrix.PerspectiveFovRH(fov, aspect, near, far);
        var frustum = new BoundingFrustum(ref vp);
        // the camera's zoom as MapLibre counts it (512-px tiles): metres per pixel straight below the eye
        double height = Math.Max(eye.Length() - _radius, 1e-9);
        double latitude = Math.Asin(Math.Clamp(eye.Y / Math.Max(eye.Length(), 1e-9), -1, 1)) * 180 / Math.PI;
        // VLGLOBE_LINE_CENTRE=1 (D13): at the view's centre, as GL JS (transform_helper.ts: cameraToCenterDistance; its zoom is
        // the scale there) - a GlobeCamera's centre point; under a tilt of 65 degrees the eye's height gave a zoom ~1.4 lower
        if (VectorRenderer.LinesAtCentreDefault && frame?.View is { } gv)
        {
            height = Math.Max(gv.HeightScene, 1e-9);
            latitude = gv.Latitude;
        }
        _centreDistance = height;
        double metresPerPixel = height * 2 * Math.Tan(fov / 2) / Math.Max(1f, screenHeight) * GlobeCoordinates.EarthRadius / _radius;
        _cameraZoom = GlobeView.ZoomOf(metresPerPixel, Math.Clamp(latitude, -85, 85)) - 1;
        var selector = new TileSelector { MaxZoom = maxZoom, ScreenSpaceError = Math.Max(0.25f, sse), Relief = _terrainTiles is null ? null : Relief,
            GroundAt = _terrainTiles is { } tt ? (lon, lat) => tt.Pyramid.HeightAt(lon, lat, 22) * tt.Source.Exaggeration : null };
        return selector.Select(eye, frustum, fov, Math.Max(1f, screenHeight), _radius);
    }

    public void Dispose()
    {
        _warning.Dispose();
        _skia.Dispose();
        _gpu.Dispose();
        foreach (var (_, gpu) in _gpuShapes.Values) { gpu.Vector?.Dispose(); gpu.PreviousVector?.Dispose(); }
        _gpuShapes.Clear();
        Reset();
        _plainTexture?.Dispose();
        foreach (var r in _retiredTextures) r.texture.Dispose();
        if (_background is not null && _backgroundShown) _root.Transform.Children.Remove(_background.Transform);
        _backgroundMesh?.Dispose();
        _backgroundTexture?.Dispose();
    }
}
