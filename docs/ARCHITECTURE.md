# VL.Globe — architecture

What exists on 2026-12-13 (0.1 plus terrain, 0.2 steps 1-3), and why it is built that way. The plan for what comes next is
[ROADMAP.md](ROADMAP.md); the failures that shaped this are [../NOTES.md](../NOTES.md); the scope
decision is `docs\GLOBE-SCOPE-PROPOSAL.md` in the repository beside this one, `vl-overworld` (§3–§5 the surface, §9 the
camera revision, both decided by the user).

## What the package is

Web Mercator raster tiles drawn on a sphere in vvvv gamma's Stride, fetching only the tiles the
camera can see at the zoom its distance earns, plus a camera that moves like a map (grabbed, zoomed
toward the cursor, never underground, north always up) and conversions between longitude/latitude
and positions on the sphere. **It does not depend on VL.Mapsui**: tiles come through BruTile, are
decoded by Stride and drawn on meshes built in C#. It shares two things with VL.Mapsui by
convention only — the tile disk-cache folders and the `Enabled`-off consent rule.

Dependencies: VL.Stride (ships with vvvv 8.0 → Stride 4.3), BruTile 5.0.6 (**pinned to
VL.Mapsui's version**: both load into one vvvv process and NuGet unifies to one BruTile),
NetTopologySuite 2.6.0 (a place on the earth is one `Coordinate` on every pin, X longitude, Y latitude), VL.NetTopologySuite. net10.0. Developed and verified on
**vvvv gamma 8.0** since 2026-12-13 (VL 2026.8.0; the move needed no change to the C# but one obsolete call, and
none to the shaders - NOTES.md 2026-12-13); `tools\Find-Vvvv.ps1` takes 8.x only. 0.1.0-alpha, on nuget.org, was
built for vvvv 7.4 (net8.0, Stride 4.2.1) and is the last version for it.

## The nodes

| node | kind | file | role |
|---|---|---|---|
| `GlobeWindow [Globe]` | **patched** process | `VL.Globe.vl` | the front door: the whole chain below in one node, with its own window; tells Globe the window's real height |
| `OpenStreetMap [Globe]` | process | `TileSources.cs` | an `HttpTileSource` for OSM, built once (an HttpTileSource owns an HttpClient and is not disposable) |
| `XyzTiles [Globe]` | process | `TileSources.cs` | any `{z}/{x}/{y}` server + its required attribution; one source per URL |
| `TileCache [Globe.Layers]` | process | `TileCache.cs` | where tile layers keep their tiles (`GlobeTileCache`, for their `Cache` pin), a size limit, Clear; scans and deletes on the thread pool, only its own `*.png` / `*.pbf` |
| `Globe [Globe]` | process | `GlobeNode.cs` (+ `.Tiles`, `.Show`, `.Background`, `.Perf`) | the engine: select → build the sphere's tiles (shape, depth, Background) → every `Input` layer on the GPU, in order; outputs one Stride `Entity` |
| `Geometry`, `FeatureLayer [Globe.Layers]` | process | `GlobeLayers.cs` | NTS geometries / features in one style → a layer for `Layers`, VL.Mapsui's shape |
| `VectorStyle [Globe.Styles]` | static | `GlobeLayers.cs` | fill, line colour, line width in pixels; unwired colours default as Mapsui's |
| `GlobeCamera [Globe]` | process | `GlobeCameraNodes.cs` | a geographic camera state and the Stride camera entity it drives, camera-relative |
| `Drag [Globe]` | process | `GlobeCameraNodes.cs` | grab the globe (input `View`, output `Result`) |
| `ZoomByWheel [Globe]` | process | `GlobeCameraNodes.cs` | zoom toward the cursor, eased (input `View`, output `Output`) |
| `DragRotate [Globe]` | process | `GlobeCameraNodes.cs` | right button: turn (sideways) and tilt (up/down) about the view's centre, MapLibre's handler (input `View`, output `Result`) |
| `GlobePositionComponent [Globe]` | process → component | `GlobePosition.cs` | stands an entity on the globe: into its `Components`; its own Transformation is then in metres (+X east, +Y up, −Z north); placed camera-relative at draw time |
| `ToGlobe`, `FromGlobe [Globe]` | static | `GlobeCoordinates.cs` | Coordinate + height ↔ Vector3, absolute scene coordinates (`ToGlobe (Coordinate)` merged into ToGlobe 2026-12-17) |
| `ScreenToGlobe`, `GlobeToScreen`, `GlobeViewInfo [Globe]` | static | `GlobeViewNodes.cs` | projection-space position ↔ lon/lat (Success: hit the globe; Visible: not on the far side or behind); the view's centre, height, heading, tilt, ground m/px and web-map zoom (Mapsui's). ScreenToGlobe hits the ground under terrain and outputs its `Height` |
| `GroundHeight [Globe]` | static | `GlobeViewNodes.cs` | the ground's height at a lon/lat under a view's terrain (0 without terrain), for ToGlobe, GlobeToScreen and the rest |
| `Pick [Globe]` | process | `GlobePickNode.cs` | the vector-tile feature under a screen position, as an NTS `Feature`; raycasts the DEM under terrain |
| `VectorTiles`, `Graticule`, `Group`, `Group (Spectral)` [Globe.Layers] | process | `GlobeLayers.cs` (+ `Engine\VectorTiles\VectorTilesStyles.cs`) | vector tiles on the GPU: from a URL (empty: OpenFreeMap) in the default style (OpenFreeMap's Liberty, embedded; plain colours for tiles of another schema), as a MapLibre style on `Style` draws them, or in a `Vector Style`'s plain colours; a lon/lat grid; layers combined into one Input |
| `MapLibreStyle (URL)`, `MapLibreStyle (File)`, `MapLibreStyle (Default)` [Globe.Styles] | process | `MapLibreStyleNodes.cs` | a MapLibre style document for VectorTiles; (Default) is the built-in Liberty |
| `StyleEditor` [Globe.Styles]; its window, `StyleEditorWindow` and `StyleEditorRequests` [hidden] | process; editor extension | `StyleEditorNode.cs`, `VL.Globe.HDE.vl`, `StyleEditorWindowNode.cs`, `StyleEditorLayer.cs`, `Engine/VectorTiles/StyleFileSession.cs` | edits the style file of the selected `MapLibreStyle (File)`: show/hide, colour, width, opacity per layer, undo; docs/DESIGN-STYLE-EDITOR.md |
| `SetLayerVisible`, `SetLayerColor`, `SetLayerWidth`, `SetLayerOpacity` [Globe.Styles] | process | `StyleLayerNodes.cs`, `Engine/VectorTiles/StyleEdits.cs` | change a style's layers by id (or `prefix*`); applied where VectorTiles loads the style; docs/DESIGN-STYLE-EDITOR.md |
| `DirectionalLight [Globe.Lights]` | process | `GlobeLightNodes.cs` | MapLibre's light (Azimuth, Polar Angle in cycles, Anchor Viewport/Map); its direction set at draw time by a TransformLink from GlobeCamera's frame; at its defaults the light the buildings have without one (`VectorRenderer.DefaultLight`); a `GlobeLight` for Environment |
| `SunLight [Globe.Lights]` | process | `GlobeLightNodes.cs` | a directional light at the sun's place for a date and time (`Engine\Lighting`), a `GlobeLight` for the Environment of Globe / GlobeWindow |
| `CenterOn`, `ZoomToLevel`, `ZoomIn`, `ZoomOut`, `FlyTo`, `ZoomToBounds` [Globe.Navigate] | process | `GlobeNavigateNodes.cs` | move a GlobeCamera's view on a Trigger's rising edge; FlyTo glides, and a drag or the wheel takes over |
| `Mapterhorn`, `XyzTerrain` [Globe.Terrain] | process | `GlobeTerrain.cs` | where the ground's heights come from (a `GlobeTerrain`, for the `Terrain` pin of Globe/GlobeWindow): Mapterhorn's open DEM, or any XYZ server of Terrarium / Mapbox RGB / GSI images; Exaggeration, Cache, Enabled (off) |

Help patches: `HowTo Open a globe window` (OpenStreetMap → GlobeWindow, the front door),
`HowTo Build your own globe scene` (the separate nodes, for a window shared with other things) and
`HowTo Place objects on the globe` (GlobePositionComponent; ToGlobe/FromGlobe as numbers — absolute, see below).

### GlobeWindow, and the wiring a patch does without it

GlobeWindow is patched in `VL.Globe.vl` like VL.Mapsui's `MapWindow`: outer pins in its Create/Update
patches reach the inner nodes by hidden links. Inside, and in `HowTo Build your own globe scene`:

```
OpenStreetMap ──Tile Source──► Globe ──Entity──► RootScene ──► SceneWindow
GlobeCamera ──Camera──► Globe.Camera, RootScene, SceneWindow.Camera, Mouse.Camera
GlobeCamera ──View──► Drag ──Result──► ZoomByWheel
Mouse [Stride.Input] ──Output──► RootScene        (it hears the window only inside the scene)
Mouse ──Position in Projection──► Drag.Position, ZoomByWheel.Position
Mouse ──Left Pressed──► Drag.Dragging ;  Mouse ──Mouse Wheel Delta──► ZoomByWheel.Wheel Delta
SceneWindow: Enable Default Post Effects = False, Present Interval = One, Enable Default Camera = False
```

- **The view's height** is how many pixels a tile texel covers, so it decides the detail. Since
  2026-11-25 nothing is wired for it: Globe's renderer reads the viewport at draw time
  (`RenderContext.ViewportState.Viewport0`) and the next frame's selection uses it - as Stride's
  `SceneCameraRenderer` takes a camera's aspect ratio, VL.Stride's `WithRenderView`/`SkiaRenderer`
  their space, and CesiumJS its drawing-buffer height. Globe's `Screen Height` is an optional pin
  (0: that). It was `SceneWindow ──Client Bounds──► Height ──► FrameDelay ──► Screen Height` in the
  patch and inside GlobeWindow (the user: vvvv gamma avoids such loops).
- **Post effects off**: SceneWindow's defaults tone-map and anti-alias the frame — map colours came
  out darker (10,26,56 shown as 0,7,50) and the text soft. Map tiles are finished pixels.
- **Present Interval One**: the pin has no default and ran `Immediate`; a fast drag tore.
- GlobeWindow also takes **`Layers`** (vector layers) and outputs **`Cursor`** (its Mouse's position in
  projection space, for ScreenToGlobe) — it hides its Mouse.

## Coordinates and units

- **Axes are Stride's `Sphere`'s**: y is north, longitude 0 / latitude 0 is +z, 90°E is +x.
  `GlobeCoordinates` and `TileGeometry.OnSphere` share the formula; four tests pin it.
- **The sphere is Web Mercator's**: WGS84's equatorial radius, 6,378,137 m (`EarthRadius`), drawn
  at `Radius` scene units (default 1). Heights are metres above it.
- **Tiles are OSM-numbered** (row 0 at the north), `TileKey(Zoom, X, Y)`.
- **Rendering is camera-relative** (ROADMAP item 1, Cesium's RTC). GlobeCamera's view matrix is
  rotation only — the eye at the origin — and the eye itself, in double, rides on the camera entity
  in an internal `GlobeCameraFrame` component, snapshotted when the view is built. Globe reads it from
  the `Camera` it is given and places every tile at `(centre × R − eye)`, subtracted in double; each
  tile's vertices are offsets from its own centre (`TileGeometry.RelativeVertices`). At street level
  a vertex lands within 0.008 mm of the truth; the absolute path was 0.54 m off
  (`CameraRelativeFacts`). **A camera without the component (OrbitCamera) is drawn absolutely**, as
  before. `ToGlobe` stays absolute (right under OrbitCamera). **Your own entities** carry a
  `GlobePosition` component instead: its processor sets a `TransformLink`, which Stride asks for the
  parent matrix in `TransformProcessor.Draw` — after the patch ran — and which finds GlobeCamera's
  frame in the scene, so no pin carries the camera and GlobeWindow's `Input` has no cycle (a
  Camera-taking transformation node was built first and dropped for that cycle).

## The engine (`Globe`, `Engine\`)

`src\VL.Globe\*.cs` is the node surface (public); `Engine\` is internal, one folder and namespace
per subsystem (`GlobalUsings.cs` names them all), and the tests mirror it in `test\VL.Globe.Tests\`:

| folder | what |
|---|---|
| `Tiles\` | which tiles (TileSelector, DrawSet), their meshes and projection, mipmaps, fades, attribution |
| `VectorTiles\` | MVT decoding (Pbf, VectorTile) into FeatureTables, the service fetching style tiles |
| `Styling\` | the MapLibre style both paths read (MapStyleDocument), expressions, shapes as a style |
| `Gpu\` | buckets (`VectorBucket*.cs`: fills/lines, symbols, circles), raster layers (`RasterTiles.cs`), the renderer, fog, atlas textures |
| `Symbols\` | GL JS's text shaping, glyphs, sprites, icons, label placement, collision and fades |
| `Camera\` | navigation, picking, the camera-relative frame |
| `Terrain\` | DEM tiles fetched and decoded (`TerrainTiles`), the pyramid and its CPU sampler (`DemPyramid`), the GPU atlas (`DemAtlas`) |
| `Lighting\` | the sun's position for SunLight |
| `Diagnostics\` | frame stats, allocation meter, the camera bench (`VLGLOBE_BENCH`) |

Tests add `Nodes\` (the public nodes), `MapLibre\` (the render tests) and `Probes\` (measurements run
by hand with `VLGLOBE_PROBE=1`).

Each frame, on vvvv's main thread:

1. **Camera pose.** The view matrix is the custom one when the camera uses it (GlobeCamera,
   OrbitCamera), else the transform; with a `GlobeCameraFrame`, the eye is put back in
   (`Translation(−eye) × view`) for selection only — culling tolerates float, drawing does not.
2. **Select** (`TileSelector`, pure): a quadtree walk from zoom 0. A tile is dropped when outside the
   frustum (Stride 4.2 tests boxes: the box round the tile's bounding sphere) or wholly behind the
   horizon (a 5 × 5 sample). It is refined while one texel would cover more than
   `Screen Space Error` pixels: the texel's width **at the tile's equator-most row** (cos φ — Cesium's
   `latitudeClosestToEquator`), over the distance **to the tile's nearest surface point** (camera
   lon/lat clamped into the tile, not its bounding sphere), × screen height / (2 tan(fov/2)).
   Default **1.41 = √2: the ideal level rounded**, as MapLibre (raster `roundZoom`) and Cesium
   (imagery `Math.round`) choose imagery; tiles show at 0.71–1.41×. Bounded by `Max Zoom` and 400.
3. **Build** the sphere's tiles (since ROADMAP 6c step 3, 2026-11-24, the globe is a sphere in its
   `Background` colour and nothing else - the user: "地球globe就是蓝色的球就结束"): `DrawSet.Requests`'
   order (each wanted tile's zoom-2 ancestor first, nearest first), at most 8 per frame; a mesh of offsets
   from the tile centre (rows and columns linear in Mercator, `SegmentsFor(zoom) = max(8, 64 >> zoom)`, caps
   to the poles) and one emissive material shared by all, the colour as a 1 × 1 sRGB texture. The tiles
   are the globe's shape and depth: the scene's entities and the buildings' shadows are tested against
   them. A transparent `Background` builds none.
4. **Draw** (`DrawSet.Resolve`, pure): each wanted tile, or its nearest built ancestor's colour on the
   square's own mesh (a stand-in); never a tile together with one of its ancestors (coplanar → z-fight).
   No fades: one colour.
5. **Every layer of the Input on the GPU, in order** (ROADMAP 6c, docs/DESIGN-RASTER-GPU.md). Raster
   layers - OpenStreetMap, XyzTiles, the first one too: `RasterTiles` per source fetches (`HttpTileSource`,
   its disk cache shared with VL.Mapsui; at most `Max Requests In Flight`, coarse first) and decodes its
   images on the thread pool with a **mip chain built on the CPU in linear light** (`MipChain`; averaging
   sRGB bytes darkens thin lines and text), and each frame gives every wanted globe tile its own square's
   image or the finest loaded ancestor's through a rectangle (stand-in and overscale alike), with GL JS's
   cross-fade both ways (`Fade Duration`; two images mixed in the shader, `own × f + ancestor × (1 − f)`;
   zooming out the finer squares fade to the coarser image before it replaces them). `VectorRenderer`'s
   `Raster` pass draws them on the tile's background grid (pole caps included), anisotropic, with the
   ground's depth, among the vector layers. Until 2026-11-24 the first raster layer was the tiles' own
   material (fades as material swaps) and the others were draped by SkiaSharp into each tile's overlay
   image (`GlobeNode.Overlays`, `Engine/Draped`); both removed.
   Geometry, FeatureLayer and Graticule are GPU layers of their
   own (`GeometryStyle`), with or without VectorTiles - the user: one way to draw them, "作为独立的
   layer存在"; drawn over every raster layer. They had been draped by Skia (`TileOverlay`, removed)
   unless a VectorTiles layer came before them. VectorTiles were draped too, by a
   SkiaSharp MapLibre painter measured against the render tests (ROADMAP 4b, 4c); judged "不太行"
   and removed with the `Rendering` pin (docs/HISTORY.md, NOTES.md 2026-11-24).
5b. **VectorTiles on the GPU** (the only way since 2026-11-24; ROADMAP 4d, docs/DESIGN-GPU-VECTOR.md) —
   MapLibre's architecture, *geometry cached, pixels drawn every frame*:
   - `VectorTile.cs` decodes an MVT layer into a `FeatureTable` (`FeatureGeometry.cs`): points, rings,
     parts, tags and ids as a few arrays, values in a `ValueTable` whose strings are made at their
     first read - no object a feature (what outlives a gen0 interval is copied by every collection
     that sees it; ROADMAP 4g). A feature is walked through one reused `StyleFeature` cursor: keep its
     `Index`, never the object. Style expressions are compiled once (`StyleExpressionCompiler.cs`).
     A lenient style (vvvv) leaves out a feature or a label it cannot draw, never the layer, and logs
     each skip once as `Globe style:`; a strict one (the render tests) refuses.
   - `VectorBucket.cs` builds one vector tile into 16-byte vertices holding their place in the tile
     (`TileProjection.cs`, the shader's `Relative`) with 16-bit indices in segments (fills
     ear-clipped here or by NTS for rings with holes; lines by the same
     `LineTessellator`, unextruded; fill outlines a line list, GL's `gl.LINES`), every style layer a
     range of one index buffer; paint that depends on the feature in the vertices, the rest uniforms
     per frame at the camera's zoom. Edges are cut to an eighth of a tile up to zoom 10 so chords
     stay above the globe under the shader's lift.
   - `GpuVectorTiles.cs` picks the vector tile for each wanted globe tile (zoom − 1 for 512-px tiles,
     overscaled past maxzoom), builds on MapLibre's worker count (half the cores, at most 6, threads
     below normal priority) and makes the tile's GPU buffers there (the device is free-threaded), stands in built
     descendants (zooming out) or the nearest built ancestor, draws a data-free background grid on
     every needed tile at once, and keeps 768 MB of GPU buffers, least recently used out.
   - `VectorRenderer.cs` is an `IGraphicsRendererBase` in VL.Stride's `EntityRendererComponent`
     (transparent stage, after the opaque tiles): one draw per layer per tile with
     `shaders\GlobeVector.sdsl`, each draw's values in one structured buffer a frame (`GvDraws`,
     column-major matrices; the draw's index bound in slot 1 with stride 0), one Apply a pass —
     lines extruded in pixels in the vertex shader, GL's edge ramp in
     the pixel shader, clipping to the tile's square by discard (rectangles overlapping by 2e-4),
     vertices lifted 0.0015 of their distance towards the eye, depth tested and not written.
     Outlines are hardware-antialiased lines blended straight (the coverage goes into alpha only).
6. **Every tile's translation** is set from this frame's eye; the **background sphere** (radius
   0.995, `Background` colour, a 1 × 1 sRGB texture — an emissive `ComputeColor` drew black) too,
   and it is drawn whenever there is a camera, Enabled or not.
7. **Evict** least-recently-used tiles beyond 600 (each raster layer its images beyond 600); **report**
   `Tiles Visible`, and the raster layers' `Tiles Loading`, `Requests Sent`, `Bytes Received`;
   `Attribution`, `Success` and `Error Message` (since 2026-12-17; was `Status`) — an error also shown on the node
   (`NodeOutcome.cs`: `NodeContext.AddPersistentMessage`), and the state logged when it changes.

`Enabled` off requests nothing and draws only the background.

### Terrain (0.2, `GlobeNode.Terrain.cs`, `Engine\Terrain\`)

Terrain is not a layer: one `Terrain` input on Globe and GlobeWindow (a `GlobeTerrain` from `Mapterhorn` or
`XyzTerrain`), as every engine keeps it apart. **Without one the ground is sea level**, so one patch works with
and without terrain (the user asked, 2026-12-13). RESEARCH-TERRAIN.md is the survey; ROADMAP 0.2 the steps.
- **DEM tiles** (`TerrainTiles`): fetched through the source's HTTP client and disk cache, decoded on workers
  (SkiaSharp, no colour conversion) into floats with a 1-px border filled from the neighbours; a 512-px tile is
  four 256-px ones a level finer. A globe tile at zoom L reads the DEM at L − 2.
- **One height function for every pass** (algorithm B): the DEM tiles in one `Texture2DArray` (`DemAtlas`,
  R32_Float, 258 × 258 a slice), each draw's slice and rectangle in its `GvDraws` element; `Elevation` in
  `GlobeVector.sdsl` raises the ground grid, the raster layers, fills, lines, label anchors and building bases
  alike (real geometry, no drape). Skirts hide cracks between levels.
- **The same sampler on the CPU** (`DemPyramid.HeightAt`, the finest DEM delivered there): the opaque tiles
  displaced, labels placed (`LabelTerrain`), buildings stood on the highest ground at their footprint, `Pick` and
  `ScreenToGlobe` raycast (bracket by min/max, step, bisect - MapLibre 6.6), `GroundHeight`, and the camera
  (below).
- **What a height is above**: `GlobePositionComponent`'s `Height Reference` - Sea Level (default, saved patches
  unchanged) or Ground; `ToGlobe` stays a plain conversion, `GroundHeight` gives the ground for it.
- Left: `GlobeToScreen` hides a place behind the sphere only, not behind a mountain.
A one-level seam where neighbours differ stays visible on a still globe; MapLibre and Cesium accept
it too — rounding makes its two sides 0.71× and 1.41× instead of 1× and 2×.

## The camera (`GlobeView`, `GlobeCameraNodes.cs`)

- **State is geographic and centred, MapLibre's** (since 2026-11-21): `Longitude`, `Latitude` of the
  point at the centre of the view, `Height` the distance from the eye to it, `Heading`, `Tilt`
  (0 = straight down, at most `Max Tilt`, 60°). At tilt 0 this is exactly the old state (the point
  below, the height above it). Rotating and tilting turn about the centre. The floor applies to the
  eye's altitude (`EyeAltitude`, GlobeCamera's `Height` output): `SetHeight` keeps
  Height ≥ Min Height / cos(tilt). Clip planes follow the eye's altitude.
- **All camera maths is double** (`D3`, with a hand-written `ToString` — the generated one recursed
  and crashed vvvv).
- **One primitive does both gestures, north up**: `BringUnderCursor(wanted, camDir)` takes the rigid
  rotation now → wanted only as a first guess, restores `Heading`, then solves longitude/latitude by
  Gauss-Newton until the point is under the cursor again. The plain rotation turned the heading by
  31° over one dragged circle (a sphere's holonomy); Cesium constrains to the polar axis and
  MapLibre's globe pan keeps the bearing.
- **The cursor arrives in projection space** (Mouse's `Position in Projection`, −1..1, y assumed up)
  and becomes a camera-space direction in doubles via GlobeCamera's projection scale. The Mouse's
  world `Ray` is not used: unprojected in float, it jittered by metres near the ground.
- **Wheel**: one notch is `Mouse Wheel Delta` 1. Each notch adds `Levels Per Notch` (0.25) to a
  pending zoom that `WheelSmoother` plays out exponentially over `Smoothing` (0.15 s), frame-rate
  independent; what is left is dropped at Min/Max Height. (MapLibre 0.151 eased 200 ms.)
- **Clip planes follow the height**: near = 0.1 × height, far = 1.1 × horizon distance + 0.01 R.
- **Tiles are filtered anisotropically**: a tilted view sees the ground at a grazing angle, where
  trilinear picks the blurriest mip.
- **Off the globe** (the cursor in space) the camera does not move — ROADMAP item 5.
- **Under terrain the centre lies on the ground** (MapLibre's `centerClampedToGround`, 0.2 step 3): at rest
  `GlobeView.SettleOnGround` moves the centre along the sight line through the middle of the screen onto the
  ground there, the eye and its direction kept, so nothing on the screen moves and the view turns, tilts and zooms
  about the ground seen; a gesture or a flight holds it (`GlobeView.Moves`). The floor is Min Height above the
  ground under the eye (`Ground`), raised at once, never lowered by itself (Cesium's `adjustHeightForTerrain`).
  A drag holds the grabbed place at its ground height; the wheel zooms toward the ground under the cursor; the
  Initial pins, FlyTo, CenterOn and a view hash put the centre on the ground. The floor reads only the ground
  under the eye: beside a steep wall the eye may come within ~50 m of it (seen at the Matterhorn, left as is).

## Threading and lifetime

Process nodes only (a static node runs 60×/s). Network work runs on the thread pool and only
enqueues bytes; every GPU resource is created and every entity added or removed in `Update`, on the
main thread. A tile from a source that has since been replaced is dropped on arrival. Raster
layers' images decode on pool threads; GPU vector buckets on VL.Globe's own worker threads (below normal
priority). **Measured in the log** while GPU vectors draw: a `Globe perf` line each second (frame
percentiles, frames over 20 ms, the node's longest Update, MB uploaded, GC collections, bytes
allocated and promoted, pauses, and every frame's parts - Update, gpu vectors, label place and
opacities, submit, upload, outside, GC - made and missed frames apart), a `Globe frame:` line taking
apart each frame over 20 ms, and for an Update over 50 ms its stages. Benches: `VLGLOBE_BENCH=pan|zoom`
with `VLGLOBE_VIEW=#...` (`CameraBench.cs`), against `tools/GLJS-Yardstick.html`; heap dumps with
`dotnet-gcdump` (installed 2026-11-23). In .NET every thread's collection stops the render thread.

## Verification

- **MapLibre's render tests** (`MapLibreGpuRenderFacts`, ROADMAP 4b/4d): fixtures fetched by
  `tools\Fetch-MapLibreFixtures.ps1` (the test fails, saying so, when they are missing), pixelmatch
  8.0.0 ported, `render-tests-gpu.json` holding the ignores and the count that may only go up.
  The drape's own run (`MapLibreRenderFacts`, 98 passing) went with the drape on 2026-11-24.
- **Tests** (`test\VL.Globe.Tests`, 421 on 2026-12-13, net10.0, no network; the GPU path's fixtures on a D3D11 device of the test's own — SkiaSharp runs in the test host): coordinates; tile geometry (exact
  seams, sag); camera-relative precision (0.008 mm vs 0.54 m); selection — the tile below at
  0.6–1.42×, **every sampled pixel of the screen** at ≤ 1.5× over seven poses (`TileCoverageFacts`;
  the tile-below test could not see a stretched row), a wrong Screen Height making text small; draw
  set; camera invariants incl. a looped drag and corner zooms leaving north up; wheel easing; mip
  chain in linear light; fade transforms and coverage. The test project references
  VL.Stride.Runtime **without** `ExcludeAssets`, or Stride's module initializer kills every test.
- **`tools\Compile-HelpPatches.ps1`** compiles every help patch with vvvvc and reads the generated C#
  for each node and for dropped links. **It cannot see inside GlobeWindow**: the package's `.vl`
  compiles to `VL.Globe.vl.dll` (vvvvc 8.0: `VL.Globe.<version>.vl.dll`) with no source. Decompile it (`ilspycmd`) and read
  `GlobeWindow_P.Update` after every change to the definition.
- **Probes by hand** (`VLGLOBE_PROBE=1`): `ViewProbe` draws a logged view offscreen
  (`VLGLOBE_VIEW=#...`; two runs of the same code differ by ~20-30 pixels of 255k, label timing),
  `ReplayProbe` replays a session's logged views in order and prints what the style skipped
  (`VLGLOBE_VIEWS_FILE`), `AllocationProbe` what building a tile allocates and keeps.
- **Rung 4 is the user's screen**: the jitter, the heading drift, the stretched row, the dark fades
  and the tearing were all seen there first.
