# The node surface — content, camera and window, 2026-11-23

The user, 2026-11-23: "现在既有layer source又有layers，怎么样做才合理？... init lat 等等的，这些有可能放给另外的
节点来做设置么？就像stride做的那样！我们需要做得专业一点，像专业的vvvv gamma package一样呀！！请广泛地搜索一下！"

Today `GlobeWindow` has three content inputs of three kinds — `Tile Source` (one raster basemap),
`Layers` (FeatureLayer, Geometry, VectorTiles) and `Input` (Stride entities) — and the camera's start
(`Initial Longitude/Latitude/Height`, `Min Height`) as its own pins. This is the survey and a proposal.

## 1. How vvvv gamma's own packs do it (read in vvvv 7.4's source patches and compiled packs)

| Node | Content | Camera / view | Pins in order (Update) |
|---|---|---|---|
| SceneWindow (Stride) | `Input`: one scene from **RootScene** | `Camera`, `Enable Default Camera` | Input, Camera, Enable Default Camera, Title, …, Clear Color, Clear, Post Effects, …, Enabled |
| SceneTexture (Stride) | `Input` | `Camera` | Input, Size, Camera, Clear Color, …, Enabled |
| Renderer (Skia) | `Input`: one layer | none (`Space`); the camera is a layer wrapper | Input, Title, …, Color, Clear, Space, Show Cursor, VSync, …, Enabled |
| SceneWidget (ImGui.Stride) | `Input` | `Camera` | as SceneWindow |
| AudioOut | `Input`: one signal | – | Input, Channel Offset |

- **One main `Input` of one type, composed upstream.** Stride: entities → `Group` (a `Child` pin
  group, grown with Ctrl+) → `RootScene` → SceneWindow. Skia: layers → `Group` ("Leftmost is drawn
  first"), a spread → `Group (Spectral)` → Renderer. No window has a pin per kind of content; extra
  kinds are optional advanced pins (Post Effects, Additional Scene Renderers).
- **The camera is a node of its own**, wired to the window's `Camera` pin right after `Input`:
  OrbitCamera — Initial Interest, Initial Yaw, Initial Pitch, Initial Distance, Initial Vertical Field
  Of View, Projection, Near/Far Clip Plane, …, Show Helper, **Reset**, **Enabled**; outputs Output
  (Entity), Position, …. It reads the mouse itself (`Auto Fetch Input Source`, on by default). It
  starts from its `Initial …` values; Reset (or holding R in the window) goes back to them.
  FlatCamera (2D): Initial Interest, Initial Height, Minimum/Maximum Height, …, Reset, Enabled.
- **SceneWindow without a camera** runs its own OrbitCamera (`Enable Default Camera`): a patch can
  start with nothing wired and still look around.
- **Source → layer, as separate nodes, where both exist:** VL.Video — VideoPlayer (a source) →
  VideoSourceToSKImage → DrawImage (a layer) → Group → Renderer. Only the layer reaches the window.
- The Gray Book: "Main input left, .. Reset typically right" (design-guidelines, Order of Pins).
- No third-party map, tile or globe pack for gamma was found (forum "Import map tiles?" 21042).

Evidence: `packs\VL.Stride.Runtime\VL.Stride.Engine.vl` (OrbitCamera, Group, RootScene, SceneWindow),
`packs\VL.Stride\help\Cameras\Explanation Overview Camera Handling.vl`, `packs\VL.Skia\help\Overview\
Explanation Camera.vl`, `…\Explanation Spectral grouping of layers.vl`, `packs\VL.Video\help\HowTo Play
a video file with Skia.vl`.

## 2. How map and globe libraries do it

(From the libraries' documented APIs; written from knowledge, not re-read page by page this time.)

| Library | Basemap | Source vs layer | Order | 3D content | Initial view |
|---|---|---|---|---|---|
| Mapsui (our sibling's engine) | a layer in `Map.Layers` | TileLayer(ITileSource) | list order, bottom first; Opacity | – | Navigator |
| MapLibre GL JS | a raster layer | `sources{}` + `layers[]` | array order; raster-opacity | layers (fill-extrusion); terrain apart | map options; flyTo |
| CesiumJS | `imageryLayers` (own collection) | ImageryLayer(ImageryProvider) | collection; alpha | `entities`, `primitives` apart; terrain apart | `viewer.camera` |
| deck.gl | a layer | data prop of the layer | array order | layers | `views` + `initialViewState` |
| OpenLayers | a layer | every layer has a `source` | collection / zIndex | – | `ol/View` object |
| Leaflet | a layer | in the layer | order added | – | map options |
| ArcGIS | `basemap` (own slot) | in the layer | index; opacity | layers; ground apart | `MapView/SceneView` object |
| iTowns | a ColorLayer | explicit Source objects | ordering API; opacity | layers; elevation a layer kind | GlobeView placement |

- **Everything on the surface is a layer in one ordered list, the basemap the bottom one** (Mapsui,
  MapLibre, deck.gl, OpenLayers, Leaflet, iTowns, WorldWind). A separate basemap slot is the product
  SDKs' (ArcGIS, Google). Raster layers stack with an opacity each, everywhere.
- **What is not draped gets its own place**: terrain (all of them), Cesium's entities and primitives.
- **The camera is its own object** (ol/View, Cesium camera, ArcGIS view, deck.gl views): the start of
  the view belongs to the camera, not to the layers.

## 3. Proposal

1. **One content input, layers composed upstream, as Skia's.** `GlobeWindow`/`Globe` take `Input`:
   one globe layer. `Group [Globe.Layers]` (a `Child` pin group, leftmost at the bottom) and
   `Group (Spectral)` (a spread) compose them. Every surface thing is a layer node:
   `OpenStreetMap` and `XyzTiles` become raster layers (with `Opacity`, `Enabled`), beside
   `VectorTiles`, `FeatureLayer`, `Geometry`. The `Tile Source` pin goes. Raster layers then stack —
   ROADMAP item 6's "several imagery layers with Opacity" becomes the engine's work under this.
2. **Raster layer nodes take their source directly** (as Mapsui's OpenStreetMap layer, and as our
   VectorTiles takes a style): one node for the common case. A separate source node only where a
   source is shared or chosen (a tile cache, an offline folder) — later, if asked.
3. **3D entities stay apart**, Cesium's way and Stride's: an optional `Scene` pin taking an Entity from
   Stride's Group (today's `Input`, renamed — `Input` becomes the layers).
4. **The camera is a node, as OrbitCamera.** `GlobeCamera`: Initial Longitude, Initial Latitude,
   Initial Height, Initial Heading, Initial Tilt, Min/Max Height, Field Of View, Max Tilt, …, **Reset**,
   **Enabled**; it reads the mouse itself (left drag, wheel, right drag), as OrbitCamera does, so Drag,
   ZoomByWheel and DragRotate stay for patches that want their own gestures. `GlobeWindow` gets a
   `Camera` pin right after `Input`; unconnected, it runs its own GlobeCamera (as SceneWindow's
   default camera). The `Initial …` and `Min Height` pins leave GlobeWindow.
5. **GlobeWindow's pins then:** Create — Bounds, Bound to Document; Update — Input, Camera, Title,
   Background, Scene*, Enabled (* optional). Outputs — View, Cursor, Attribution, Status.

Where this differs from the survey, on purpose: the camera node also does the gestures by default
(OrbitCamera does; FlatCamera too) — kept, since a map that does not move under the mouse surprises.

Breaking changes are fine: VL.Globe is 0.0.1-alpha, unpublished. VL.Mapsui's `Map` takes a spread of
layers and the start of the view as its own pins — the family would follow later, if wanted.

## 4. Decided (the user, 2026-11-23)

- **One `Input` + Group** (as Skia): every surface thing a layer, `Group [Globe.Layers]` and
  `Group (Spectral)` compose them; OpenStreetMap and XyzTiles become layers; today's `Input` (Stride
  entities) becomes the optional `Scene`.
- **GlobeCamera as OrbitCamera**: Initial … pins, Reset, Enabled, the mouse read by the camera;
  GlobeWindow's `Camera` pin, its own camera when none is wired; the Initial pins leave GlobeWindow.
- Order of the work: layers first (step 1), the camera second (step 2), each verified and committed.

## 5. As built

- **Step 1, layers — built 2026-11-23**, seen in vvvv (the bench's VectorTiles into Input; the shapes help
  patch's OpenStreetMap + Geometry through Group). GlobeWindow: Bounds, Bound to Document | Input, Title,
  Initial Longitude, Initial Latitude, Initial Height, Min Height*, Background, Scene*, Enabled | View,
  Cursor, Longitude, Latitude, Height, Attribution, Status. Several raster layers: the bottom one is drawn,
  the rest named in Status (stacking: ROADMAP item 6).
- **Step 2, the camera — built 2026-11-23**, seen in vvvv (wired and own camera; the camera's drag logic
  alive on the window's mouse). GlobeCamera: Initial Longitude, Initial Latitude, Initial Height, Initial
  Heading, Initial Tilt, Min Height, Max Height, Field Of View, Max Tilt, Radius, Mouse*, Screen Height*,
  Reset, Enabled | Output, View. GlobeWindow: Bounds, Bound to Document | Input, Camera, Title, Background,
  Scene*, Enabled | View, Cursor, Attribution, Status. The help patches got a GlobeCamera where their
  window had Initial values, and GlobeViewInfo where they read the height. The feel of the gestures:
  the user's to judge.

## 6. Since then - decisions that shaped nodes (2026-11-24 to 12-13)

| decision | whose, when | what it means for a node |
|---|---|---|
| A layer kind has one draw path | the user, 11-24 ("one way, with or without VectorTiles") | Geometry, FeatureLayer and every raster layer are GPU layers of their own, in the Input's order; no special case kept beside the general one |
| The globe draws no imagery of its own | the user, 11-24 ("地球globe就是蓝色的球就结束") | `Background` is a colour; imagery is always a layer |
| No value wired back from downstream | the user, 11-25 | the view's size is read at draw time; `Screen Height` is optional, 0 = from the view |
| An NTS feature goes out as `Feature` | survey of 41 VL assemblies, 11-25 | `Pick` outputs the concrete type, so it links to GetAttribute without CastAs |
| `SunLight` outputs `Entity` | 34 of 37 uses of vvvv's lights, 11-25 | a light is a Stride entity; the buildings read the scene's first directional light. Wired into `Environment` since 12-21 (next row) |
| **Input, Scene, Environment** | the user, 12-21 ("方案2更加合理"), after a survey of deck.gl, CesiumJS, MapLibre, ArcGIS, Cesium for Unreal | GlobeWindow: `Input, Terrain, Scene, Environment, Camera, Title, Background, Enabled`. Datasets in map coordinates (flat or 3D) are layers in Input; single Stride objects go into Scene with GlobePositionComponent; lights (later sky, fog) into Environment. docs/DESIGN-NODES-3.md |
| `TileCache` is a node, a value on a `Cache` pin | the user, 11-28 ("这也是重要的节点") | Folder, Max Size, Max Age, Clear, Enabled -> one cache into OpenStreetMap, XyzTiles, VectorTiles; a path is a node's pin, never a default |
| Five inputs are fine when each is wanted | the user, 11-28 ("输入不超过四个的规则也不用那么死板") | `Max Age` is a pin; the count is a guide, the user cuts |
| The default has a limit too | the user, 11-28 ("默认缓存也带一个上限吧") | with no TileCache connected the default folders are held to 4096 MB and 7 days |
| A node that deletes files | 11-28 | only files of its own kind (*.png, *.pbf), under its own folders, off the main thread, each deletion logged; an unusable folder switches it off, never back to the default |
| A window that is on by default is not switched by a help patch's toggle | the user, 11-28 ("GlobeWindow的enable是默认on的，所以不应该连线") | the help's Enabled toggle drives the layers that fetch; the window opens as it would in a patch of the user's |
| **A layer that fetches is off by default; windows and renderers are on** | the user, 11-28 ("我以为xyz什么的默认也是关的，只有render默认是开就行"), and a count of vvvv's own packs the same day: of the patched nodes that open a network or a device, UdpClient, UdpServer, OSCServer, ArtNet, TUIOClient, FirmataDevice, NamedPipe, SerialPort, ClockSync, VideoPlayer, AudioPlayer are off, only VideoIn is on; Skia's Renderer, SceneWindow and the renderers are on | `OpenStreetMap` and `XyzTiles` are off like `VectorTiles` (they were on since 11-23); `GlobeWindow`, `Globe`, `GlobeCamera`, the layers that fetch nothing (Geometry, FeatureLayer, Graticule, Group) stay on. A forgotten link now shows a blue globe instead of fetching in silence: five help patches had an unlinked OpenStreetMap that fetched when opened |
| Vector tiles lead the help | the user, 11-28 | Overview: an Explanation of every node, the first window draws VectorTiles, an Example |
| Widgets wait | the user, 11-28 ("小部件不是很想做") | ScaleBar, ZoomButtons, Click are not in 0.1 |
| Terrain is not a layer | the user, 11-28, agreeing to RESEARCH-TERRAIN.md ("我同意你的建议") | an input of its own, `Terrain` on Globe and GlobeWindow, fed by `Mapterhorn` or `XyzTerrain` [Globe.Terrain] (Exaggeration, Cache, Enabled off - it fetches) |
| One globe with and without terrain; a height says what it is above | the user, 12-13 ("加地形和不加地形是不是两套系统") - answered: no ground = ground at sea level, as Cesium (an ellipsoid terrain), MapLibre (`setTerrain`) and Google Earth; and the three-way choice of every 3D globe (Cesium HeightReference, Google AltitudeMode, KML altitudeMode, ArcGIS elevationInfo) reduced to two, "clamp" being Ground with 0 | `Terrain` stays one input of Globe/GlobeWindow; `GlobePositionComponent` gains `Height Reference` (Sea Level default, saved patches unchanged); `GroundHeight [Globe]` (View, Longitude, Latitude -> Height) for ToGlobe and the rest; `ScreenToGlobe` gains `Height`. Lon/lat stay two pins like VL.Globe's other nodes until the family's one-Coordinate rule (12-12) reaches this package |
| Effects of Stride's are not taken over wholesale | survey + prototype, 11-28 (docs/DESIGN-EFFECTS.md) | they assume metres and the scene's depth; the wall's ambient occlusion and the ground halo are computed from the geometry; a screen-space pass is a prototype behind a switch |

The surface on 2026-11-28, 33 nodes: `GlobeWindow`, `Globe`, `GlobeCamera`, `Drag`, `ZoomByWheel`, `DragRotate`,
`GlobeViewInfo`, `ScreenToGlobe`, `GlobeToScreen`, `ToGlobe`, `ToGlobe (Coordinate)`, `FromGlobe`,
`GlobePositionComponent`, `Pick` [Globe]; `OpenStreetMap`, `XyzTiles`, `VectorTiles`, `Geometry`, `FeatureLayer`,
`Graticule`, `Group`, `Group (Spectral)`, `TileCache` [Globe.Layers]; `MapLibreStyle (URL)`,
`MapLibreStyle (File)`, `VectorStyle` [Globe.Styles]; `FlyTo`, `CenterOn`, `ZoomToBounds`, `ZoomToLevel`,
`ZoomIn`, `ZoomOut` [Globe.Navigate]; `SunLight` [Globe.Lights]. Since then (0.2, terrain): `Mapterhorn`,
`XyzTerrain` [Globe.Terrain] (11-28) and `GroundHeight` [Globe] (12-13) - 36 nodes. The table that the tools check is
`tools\Nodes.psd1`.
