# deck.gl 9.x against VL.Globe - a gap analysis (2026-12-25)

What deck.gl offers, layers and the machinery behind them, set against what VL.Globe has on `main` today (94f026c). The
aim is to find the most basic set of features for data visualisation on a globe.
This page extends [DATAVIZ-LAYERS.md](DATAVIZ-LAYERS.md), which surveyed the layer kinds and the colour scales, and does
not repeat it. It also builds on [../DESIGN-DATAVIZ.md](../DESIGN-DATAVIZ.md) (positioning A, steps 1-7 built) and
[../DESIGN-NODES-3.md](../DESIGN-NODES-3.md) (Input / Scene / Environment).

The source is deck.gl's own documentation, read 2026-12-25. The current release is **9.4, "Release date: September
5, 2026"** (https://deck.gl/docs/whats-new). Quotes come through the WebFetch extractor: short phrases are verbatim and
longer items are close paraphrases. **[unverified]** marks what the pages read here did not say.

VL.Globe's nodes, from `src/VL.Globe` (2026-12-25), the ones that matter here:
- Input layers: `OpenStreetMap`, `XyzTiles`, `VectorTiles`, `Geometry`, `FeatureLayer`, `Graticule`, `Hillshade`,
  `Group`.
- Terrain: `Mapterhorn`, `XyzTerrain`.
- Styles: `VectorStyle`, `MarkerStyle`, `IconStyle`, `LabelStyle`, `StyleByValue`, `StyleByCategory`, `StyleByGeometry`,
  `Extrusion`, `MapLibreStyle (URL/File/Default)`, `SetLayer*`, `StyleEditor`.
- Interaction: `Pick`, `ScreenToGlobe`, `GlobeToScreen`, `GroundHeight`.
- Camera: `GlobeCamera`, `FlyTo`, `ZoomTo*`, `CenterOn`.
- Scene and lights: `GlobePositionComponent`, `DirectionalLight`, `SunLight`.

One fact about the engine shapes the whole table. FeatureLayer and Geometry become a GeoJSON source, cut into tiles as GL
JS does with geojson-vt (`Engine/Gpu/GpuVectorTiles.cs`), and are then drawn by MapLibre style layers (fill, line,
circle, symbol, fill-extrusion). That is MapLibre's model: tile once, then draw every frame. deck.gl's model is instanced
attributes per object. Section D comes back to this.

---

## A. Feature by feature

Gap: **none** = VL.Globe has it; **small** = a pin or a style node away; **large** = a new draw path, a new kind of
data, or a new subsystem.

### A1. Layers (deck.gl catalogue: https://deck.gl/docs/api-reference/layers - Core 13, Aggregation 5, Geo 13, Mesh 2)

On the globe, deck.gl's GlobeView page says HeatmapLayer and ContourLayer "currently do not work in this view", and that
TileLayer/MVTLayer and TerrainLayer are experimental there (https://deck.gl/docs/api-reference/core/globe-view). In
9.4: "IconLayer, TextLayer and billboard ScatterplotLayer render on GlobeView", "LineLayer and ArcLayer render on
GlobeView", and Terrain and Tile3D "render correctly on GlobeView" (https://deck.gl/docs/whats-new).

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Points: circles sized/coloured per object | ScatterplotLayer: getPosition, getRadius, getFillColor; `radiusUnits` 'meters' by default, `billboard` false (https://deck.gl/docs/api-reference/layers/scatterplot-layer) | `MarkerStyle` + `StyleByValue` / `StyleByCategory` on FeatureLayer; 7 SDF shapes | small | sized in screen pixels only, by decision (DESIGN-DATAVIZ 3c). deck.gl's default is metres, with min/max pixel clamps |
| Icons | IconLayer: atlas or auto-packed URLs, `sizeUnits` pixels, `billboard` true, `mask` tints (https://deck.gl/docs/api-reference/layers/icon-layer) | `IconStyle` (SKImage, collision as the basemap's) | none | no tint, one picture per style; a picture chosen per feature would be StyleByCategory over icons (not supported: "leaves icons as they are") |
| Text | TextLayer: `characterSet` ASCII 32-128 by default, `fontFamily` Monaco, SDF optional, `background`, `maxWidth`, no collision of its own (https://deck.gl/docs/api-reference/layers/text-layer) | `LabelStyle`: local fonts and CJK, halo, collision, along lines, polygon pole of inaccessibility | none (ahead) | see C |
| Lines / paths | PathLayer: `widthUnits` 'meters', `widthMinPixels`, `capRounded`, `jointRounded`, `billboard`, per-vertex colour (https://deck.gl/docs/api-reference/layers/path-layer); LineLayer for segments | `VectorStyle` (width in px, dash, cap, join) | small | no width in metres, no per-vertex colour (gradient along a path), no width per feature except StyleByValue |
| Polygons, extruded | PolygonLayer / SolidPolygonLayer, GeoJsonLayer (filled, stroked, extruded, wireframe) | `VectorStyle`, `Extrusion` (height from an attribute x Scale) | none | no base height (fill-extrusion-base) and no wireframe: Extrusion's pins are Input, Attribute, Scale; Extrusion is MapLibre's fill-extrusion |
| GeoJSON composite | GeoJsonLayer: points as circle/icon/text, combinable (DATAVIZ-LAYERS 1.2) | `FeatureLayer` + `StyleByGeometry` | none | |
| Columns (3D bars at points) | ColumnLayer: getElevation in metres (1000), radius in metres, `diskResolution` 20, `coverage`, `extruded` true (https://deck.gl/docs/api-reference/layers/column-layer) | none (a buffered polygon + Extrusion comes close) | large | a primitive of HexagonLayer and GridLayer too: building it opens the aggregation layers |
| Arcs (OD flows) | ArcLayer: `greatCircle` false, getHeight, getTilt -90..90, source/target colour, `widthUnits` 'pixels', `numSegments` 50 (https://deck.gl/docs/api-reference/layers/arc-layer); GreatCircleLayer | none (`HowTo Draw great-circle lines`: flat, via VL.PROJ's Densify (Geodesic)) | large | needs lines off the ground (3D paths), a gradient, and per-object height |
| Bitmap on bounds | BitmapLayer | none (XyzTiles only) | small | one image on a lon/lat box; the Raster pass could take it |
| Point clouds | PointCloudLayer: position, normal, colour, `sizeUnits` pixels (DATAVIZ-LAYERS 1.2) | none | large | LAS/COPC readers missing too |
| Grid cells (quadkey/H3/S2/geohash/A5) | QuadkeyLayer, H3HexagonLayer, H3ClusterLayer, S2Layer, GeohashLayer, A5Layer (new in 9.2, https://deck.gl/docs/whats-new) | none | small (once data is polygons) | each is "index -> polygon" and then PolygonLayer. In VL: a node per index system producing NTS polygons, FeatureLayer draws them. H3 has a .NET port [unverified] |
| Heatmap (KDE) | HeatmapLayer: `radiusPixels` 30, SUM/MEAN, `colorDomain` from the viewport if unset, `debounceTimeout` 500 ms (https://deck.gl/docs/api-reference/aggregation-layers/heatmap-layer); not in GlobeView | none | large | MapLibre's heatmap layer type is not in the engine either (the engine handles circle, symbol, fill-extrusion, raster, fill, line) |
| Hexbin / grid aggregation | HexagonLayer, GridLayer: GPU by default, COUNT/SUM/MEAN/MIN/MAX, `colorScaleType` quantize, `radius` 1000 m (https://deck.gl/docs/api-reference/aggregation-layers/hexagon-layer) | none | large | on a globe the bins must be in metres on the ground (H3 is the globe-safe grid) |
| ScreenGrid, Contour | ScreenGridLayer, ContourLayer (marching squares; not in GlobeView) | none | large | rare in galleries; later |
| Trips (animated paths) | TripsLayer: getTimestamps per vertex, `currentTime` "the playhead", `trailLength`, `fadeTrail`; timestamps are 32-bit floats, so "raw unix epoch time can not be used" (https://deck.gl/docs/api-reference/geo-layers/trips-layer) | none | large | needs a per-vertex attribute (time) in the line shader; a playhead pin |
| Instanced meshes | SimpleMeshLayer (getOrientation, getScale, getTransformMatrix), ScenegraphLayer (glTF) (DATAVIZ-LAYERS 1.2) | Scene + `GlobePositionComponent`, one Stride entity each | small to large | fine for tens of models. For thousands, a layer that instances one model per feature is missing (Stride has InstancingComponent [unverified for camera-relative use]) |
| Raster tiles, vector tiles, WMS | TileLayer, MVTLayer, WMSLayer (experimental) | `XyzTiles`, `OpenStreetMap`, `VectorTiles` (with a MapLibre style) | none (ahead) | no WMS; see C for styles |
| Terrain | TerrainLayer (Martini mesh, `elevationDecoder`) (https://deck.gl/docs/api-reference/geo-layers/terrain-layer) | `Mapterhorn`, `XyzTerrain`, `Hillshade` | none (ahead) | |
| 3D Tiles / I3S | Tile3DLayer: b3dm, i3dm, pnts, I3S; loaders Tiles3D / CesiumIon / I3S; a Google 3D Tiles example (https://deck.gl/docs/api-reference/geo-layers/tile-3d-layer) | none | large | the one large format every 3D globe peer reads (CesiumJS natively, ArcGIS, kepler.gl experimental) |

### A2. Data model and loading

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Data + accessors | `data`: array, iterable, URL, async iterable, or binary `{length, attributes}`; accessors `get*` per object (https://deck.gl/docs/api-reference/core/layer) | features (NTS) + style nodes naming an attribute (kepler.gl's "colour by field") | different, not missing | see D1 |
| Columnar / binary attributes | `data.attributes.getPosition` as typed arrays or GPU buffers, "only work with primitive layers"; ~1M items at 60 fps, 10-20 fps near 10M (https://deck.gl/docs/developer-guide/performance) | none: every feature goes through geojson-vt tiling | large | vvvv spreads are columns already. A layer that takes `Spread<Vector2/Color4/float>` would be deck.gl's fast path |
| Change detection | shallow compare of `data`, `dataComparator`, `updateTriggers` per accessor; "changing `data` will update _all_ buffers" (performance page) | object identity (VL); a style built once ("should reach 1 and stay there"); DESIGN-DATAVIZ 1: "every frame walks every coordinate to detect a change" | small | the per-accessor partial update is the missing part: a colour change re-tiles everything |
| Incremental / streamed data | async iterables: "only updates the sub buffers for the new rows" (performance page) | none (VL.NetTopologySuite.GeoJSON has a Reactive reader feeding whole features) | small to large | live data (sensors, vehicles) is C's core case |
| Loaders | loaders.gl: Table (CSV, JSON, NDJSON, Arrow, Parquet) plus GIS, Image, Mesh, Scenegraph, 3D Tiles categories (https://loaders.gl/docs/specifications/category-table) | the family's readers: GeoJSON, OSM, NTS WKT/WKB; VL's CSV | small | GeoParquet/FlatGeobuf/Arrow are the large-data formats; shapefile via NTS.IO [unverified] |
| `dataTransform`, `onDataLoad` | yes (layer page) | Success / Error Message pins | none | |

### A3. Picking

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Hover and click | `pickable`, `onHover`, `onClick`; info = picked, index, layer, sourceLayer, object, coordinate, x, y, viewport (https://deck.gl/docs/developer-guide/interactivity) | `Pick`: Output (topmost Feature), Hit, Layer, Coordinate, Features, Layers; FeatureLayer, Geometry, VectorTiles | none | done by geometry on the CPU, not by a colour buffer |
| Picking radius | `pickingRadius` 0 by default (https://deck.gl/docs/api-reference/core/deck) | `Tolerance` in pixels | none | |
| Multi-picking | `pickMultipleObjects`, `depth` 10 (deck page) | `Features` (all under the cursor) | none | |
| Rectangle pick | `pickObjects` (deck page) | none | small | box selection: a node over the same index |
| **Auto-highlight** | `autoHighlight`, `highlightColor` [0,0,128,128], `highlightedObjectIndex`; MVTLayer `highlightedFeatureId` (layer page; https://deck.gl/docs/api-reference/geo-layers/mvt-layer) | none | small to large | the most visible interaction missing. Needs a feature id carried to the GPU and a uniform "highlight id"; see D |
| Tooltip | `getTooltip` returns text or html (interactivity page); kepler.gl: choose the fields shown (https://docs.kepler.gl/docs/user-guides/g-interactions) | Pick's Feature, drawn by the user's own Skia/Stride text | small | a patch pattern, not a node; a help patch would do |
| 3D picking | `pickable: '3d'` gives the depth (layer page) | ScreenToGlobe on the DEM; whether Pick hits a building's wall is not read here [unverified] | small | |

### A4. Transitions and animation

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Attribute transitions | `transitions: {getRadius: 600}`, interpolation (duration, easing) or spring (stiffness 0.05, damping 0.5), `enter` for new rows, done "on the GPU" (https://deck.gl/docs/developer-guide/animations-and-transitions) | none | large | in vvvv a user can drive a value by a Damper/LFO. But per-feature tweening, the old value against the new one per object, needs both buffers on the GPU. Not possible while a change re-tiles |
| Camera transitions | FlyToInterpolator (duration 'auto' from `speed`), LinearInterpolator (same page) | `FlyTo` (great circle with a height arc), `ZoomTo*`, inertia | none | |
| What drives animation | "update the layers' props on every frame"; `_animate` forces redraw (deck page) | vvvv evaluates every frame anyway | none (ahead) | the vvvv advantage: time is a pin |
| Time playhead | TripsLayer `currentTime`; TimelineWidget (experimental, 9.2) (https://deck.gl/docs/api-reference/widgets/overview); kepler.gl: filter on a timestamp, speed 1x/2x/4x, "rolling time window" (https://docs.kepler.gl/docs/user-guides/h-playback) | none | large | the same mechanism as A5's range filter on a time value, plus a trail fade |
| Time-dynamic entities | CesiumJS: SampledPositionProperty (`addSample`, interpolation, extrapolation) (https://cesium.com/learn/cesiumjs/ref-doc/SampledPositionProperty.html); CZML "a time-dynamic graphical scene" (https://github.com/AnalyticalGraphicsInc/czml-writer/wiki/CZML-Guide) | GlobePositionComponent driven by the user's patch | small | in vvvv, sampling a track at time t is a patch; a helper node "position at time" over a timestamped LineString would cover it |

### A5. Layer extensions (https://deck.gl/docs/api-reference/extensions/overview: nine)

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| GPU filter by range / category | DataFilterExtension: 1-4 numeric values, `filterRange`, `filterSoftRange` (fade in/out), size/colour transform in the soft band, categories, `countItems` (https://deck.gl/docs/api-reference/extensions/data-filter-extension) | none (filter features in the patch: re-tiles) | large | **the key to time playback and interactive filters.** A per-feature float on the GPU plus a range uniform: no rebuild while the slider moves |
| Brushing | BrushingExtension: radius in metres round the pointer, source / target / both (https://deck.gl/docs/api-reference/extensions/brushing-extension) | none | small (after filter) | |
| Dash, offset | PathStyleExtension: getDashArray, dashJustified, getOffset in stroke widths (https://deck.gl/docs/api-reference/extensions/path-style-extension) | `VectorStyle` Line Dash | small | no line offset (MapLibre line-offset also unsupported; DESIGN-DATAVIZ 3c) |
| Fill patterns | FillStyleExtension: atlas or procedural hatch/dots, per feature (https://deck.gl/docs/api-reference/extensions/fill-style-extension); works on GlobeView since 9.4 | none (no fill-pattern in the engine's source) | small | |
| Collision of points | CollisionFilterExtension: priority -1000..1000, groups, approximate, on the GPU (https://deck.gl/docs/api-reference/extensions/collision-filter-extension) | symbol placement (IconStyle, LabelStyle Allow Overlap) | none | MarkerStyle is a MapLibre circle layer, and circles take no part in symbol collision [unverified for the engine] |
| Clip to a box | ClipExtension: `clipBounds`, across the antimeridian (https://deck.gl/docs/api-reference/extensions/clip-extension) | none | small | |
| Mask by a geofence | MaskExtension: a mask layer, `maskByInstance`; "Masking is not supported in GlobeView" (https://deck.gl/docs/api-reference/extensions/mask-extension) | none | large | deck.gl lacks it on the globe too |
| Follow the terrain | TerrainExtension: `offset` (lift anchors) or `drape` (texture, "All altitude and extrusion ... ignored"); experimental (https://deck.gl/docs/api-reference/extensions/terrain-extension) | everything on the ground follows the DEM; Height Reference on GlobePositionComponent | none (ahead) | |
| 64-bit | Fp64Extension: "lnglat" only; GlobeView, OrbitView, OrthographicView not supported (https://deck.gl/docs/api-reference/extensions/fp64-extension) | camera-relative doubles everywhere | none (ahead) | see C |

### A6. Coordinate systems and precision

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| lon/lat/alt | `'lnglat'`; GlobeView "Only supports 'lnglat'" (coordinate systems page: https://deck.gl/docs/developer-guide/coordinate-systems; globe-view page) | lon/lat (SRID 0/4326; 3857 converted; others refused) | none | |
| Metre offsets from an origin | `'meter-offsets'`, `'lnglat-offsets'` + `coordinateOrigin`; "x ... east, y ... north, z ... up" | `GlobePositionComponent`: metres, +X east, +Y up, -Z north (Stride's axes) | small | only for Scene entities. A data layer with an origin is missing (a building survey in local metres) |
| `modelMatrix` | 4x4, useful with METER_OFFSETS and CARTESIAN | an entity's transform under GlobePositionComponent | none | |
| Altitude (Z) | positions are `[lng, lat, alt]` | Z dropped: "every shape on the ground" (DESIGN-DATAVIZ 3b) | large | arcs, 3D paths (flights, drones), point clouds and columns on roofs all need Z. The single largest model gap |
| Precision | offset modes linearise locally; dynamic translation in common space against 32-bit floats (coordinate systems page); GlobeView "No high-precision rendering at high zoom levels (> 12)" | camera-relative, double maths, 0.008 mm vs 0.54 m in tests (ARCHITECTURE "Tests") | none (ahead) | |

### A7. Units

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| meters / pixels / common | `radiusUnits`, `widthUnits`, `sizeUnits`; "1 common unit equals 2 ** z pixels"; in GlobeView 512 common = the Earth's diameter (coordinate systems page) | pixels for markers, icons, labels, line widths; metres for Extrusion | small | a metres option for line width and marker radius (a road 12 m wide, a 500 m radius); MapLibre's circle-pitch-scale map and line width by zoom come close |
| min/max pixels | radiusMinPixels / MaxPixels, widthMinPixels, sizeMinPixels | none | small | needed once metres exist |
| billboard | per layer: Scatterplot false, Path false, Icon/Text true | markers, icons and labels face the screen (MarkerStyle: circle-pitch-scale viewport, DESIGN-DATAVIZ 3c); no option to lay them flat | small | |

### A8. Lighting, effects, GPU parameters

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Lights | LightingEffect: one AmbientLight, DirectionalLights (two by default), PointLights; shadows experimental (`_shadow`) (https://deck.gl/docs/api-reference/core/lighting-effect) | Environment: `DirectionalLight`, `SunLight`; shadows of buildings (DESIGN-LIGHT) | small | no point or ambient light node; Stride's own lights in Scene add |
| Material per layer | `material` on Column, Mesh, PointCloud (layer pages) | buildings' material fixed; Scene models use Stride materials | small | |
| Post effects | PostProcessEffect(luma.gl shader module) (https://deck.gl/docs/api-reference/core/post-process-effect) | SceneWindow post effects off by design; SSAO prototype (DESIGN-EFFECTS) | small | vvvv's own post-FX are available to users |
| Blending / depth per layer | `parameters` "applied temporarily while rendering this layer only" (layer page) | `Opacity` per layer; `Group (Spectral)` | small | additive blending (glowing points, flows) is a media-art staple. A Blend pin on a layer |

### A9. Aggregation

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| CPU and GPU aggregators | CPUAggregator, WebGLAggregator. "GPU is much faster than CPU" above 100K; GPU 33 % slower at 25K, 1144 % faster at 1M; filter and mask "only work with GPU aggregation"; GPU hides which points are in a cell (https://deck.gl/docs/api-reference/aggregation-layers/overview) | none | large | a CPU aggregator to NTS polygons + FeatureLayer is the cheap first step and keeps Pick working |
| Operations | SUM, MEAN, MIN, MAX, COUNT; getColorWeight / getElevationWeight (hexagon page) | none | large | |
| Scales | `colorScaleType` linear / quantize / quantile / ordinal; `elevationScaleType` linear / quantile; `colorDomain` auto; `upperPercentile`; `onSetColorDomain` (hexagon page) | `StyleByValue`: linear between Min and Max, optional colour steps evenly spaced; `StyleByCategory` = ordinal | small | quantile, jenks (kepler.gl) and log/sqrt (kepler.gl radius = sqrt, DATAVIZ-LAYERS 2.3) missing. Domain is manual (no auto min/max) |
| Colour ramps | `colorRange` ColorBrewer YlOrRd 6 (hexagon page) | yellow-to-red default, `Colors` spread | small | named palettes (ColorBrewer, viridis) as a node |
| Legend | no Legend widget in deck.gl (https://deck.gl/docs/api-reference/widgets/overview); kepler.gl "Display a legend for visible layers on the map" (https://docs.kepler.gl/docs/user-guides/m-map-settings) | none | small | the domain and breaks as outputs (deck.gl's onSetColorDomain); drawing it is the user's Skia |

### A10. Views, multi-view, basemap interleaving

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| View kinds | MapView, GlobeView (experimental), FirstPersonView, OrbitView, OrthographicView (https://deck.gl/docs/developer-guide/views) | the globe only (GlobeCamera); Stride cameras in Scene | none for the purpose | a flat Mercator view is VL.Mapsui's job |
| Multi-view | views array, `viewState` per view id, `layerFilter` per view (views page) | several GlobeWindows / Globe + SceneWindow by hand (HowTo Build your own globe scene) | small | a minimap = a second window; one `TileCache` can feed both |
| Interleaving with a basemap | MapLibre overlaid or interleaved, `beforeId` "render the layer under map labels" (https://deck.gl/docs/developer-guide/base-maps/using-with-maplibre); MapLibre v5 globe in 9.1 (whats-new) | one engine: every layer in Input order; Hillshade's `Slot` puts a layer among a style's layers | none (ahead) | `Slot` (Top / Middle) is a pin of Hillshade only: FeatureLayer always draws over the style, never under its labels |

### A11. Tiles and index grids

| feature | deck.gl | VL.Globe today | gap | notes |
|---|---|---|---|---|
| Generic tile loader | TileLayer: `getTileData`, `renderSubLayers`, `refinementStrategy` 'best-available', `maxCacheSize`, `extent`, `zRange` (https://deck.gl/docs/api-reference/geo-layers/tile-layer) | inside the engine (tile selection, fades, `TileCache`) | small | user-defined tiles of data (e.g. a tiled API of points) not exposed |
| MVT | MVTLayer: `binary` 2-3x faster, `uniqueIdProperty`, `highlightedFeatureId`, styled by GeoJsonLayer props, no style document (mvt page) | `VectorTiles` + MapLibre style; Pick | none (ahead) | |
| Terrain tiles | TerrainLayer, `operation` terrain for the extension | Mapterhorn / XyzTerrain | none | |
| 3D Tiles / I3S | Tile3DLayer (see A1) | none | large | |
| Quadkey / H3 / S2 / Geohash / A5 | geo layers (A1) | none | small | |

---

## B. The basics, ranked

Judged by two things. First, presence in deck.gl **and** kepler.gl **and** one of ArcGIS/CesiumJS (DATAVIZ-LAYERS 4 and
the tables above). Second, how often galleries use it: deck.gl's examples, kepler.gl's sample maps and ArcGIS's
visualisation guide all open with these [gallery frequency judged from the catalogue and guide pages, not counted].

| # | basic | VL.Globe | what is missing |
|---|---|---|---|
| 1 | Basemap: raster/vector tiles, a light/dark style | **has** | - |
| 2 | Points coloured and sized by a value or category | **has** (MarkerStyle + StyleByValue/Category) | size in metres; sqrt scaling for area |
| 3 | Choropleth: polygons filled by value with a classification (quantize, quantile, natural breaks, ordinal) | **partial** (linear + steps, ordinal) | quantile, jenks, auto domain, named ramps |
| 4 | Lines and paths with colour/width by value | **has** (VectorStyle + StyleByValue) | width in metres, colour along a path |
| 5 | Hover/click picking with the object's attributes (tooltip) | **has** (Pick) | a tooltip help pattern |
| 6 | **Highlight of the picked feature** | **none** | id on the GPU + highlight colour |
| 7 | Labels and icons | **has** | per-feature icon choice |
| 8 | Extruded polygons by value (3D buildings, 3D choropleth) | **has** (Extrusion) | base height |
| 9 | **Legend / the scale's breaks as data** | **none** | domain and breaks as outputs |
| 10 | **Arcs / OD flows (great circle, height)** | **none** | 3D lines off the ground |
| 11 | **Heatmap** | **none** | KDE pass; metres or pixels decision (DATAVIZ-LAYERS 7.2) |
| 12 | **Hexbin / grid aggregation with colour and height (columns)** | **none** | aggregator + ColumnLayer |
| 13 | **Filter by range / category, and time playback with trails** | **none** | GPU filter value per feature; playhead; TripsLayer |
| 14 | Terrain with data on it | **has** (ahead of deck.gl) | - |
| 15 | 3D Tiles (photogrammetry, Google tiles, city models) | **none** | a whole subsystem (tileset traversal, b3dm/glTF, camera-relative placement) |

Seven of the fifteen are there (1, 2, 4, 5, 7, 8, 14) and one is partial (3). The missing seven split in two:
- **Machinery** (6, 9, 13): highlight, legend outputs, GPU filtering and time. These cut across every layer.
- **Layer kinds** (10, 11, 12, 15): arcs, heatmap, aggregation with columns, 3D Tiles. deck.gl's identity is in these.

---

## C. Where VL.Globe already goes past deck.gl's GlobeView (each with its source)

1. **Precision at street level.**
   - deck.gl's GlobeView: "No high-precision rendering at high zoom levels (> 12). Features at the city-block scale may not
     be rendered accurately" (globe-view page).
   - Fp64Extension does not support GlobeView (fp64 page).
   - kepler.gl's globe: "Zoom is limited to roughly levels 2 to 12", and Flow, S2 and 3D Tiles layers are unsupported
     there (https://docs.kepler.gl/docs/user-guides/m-map-settings).
   - VL.Globe renders camera-relative with double maths, judged at street level since 2026-11-09 (ARCHITECTURE,
     CLAUDE "The user's standard").
2. **Terrain.**
   - deck.gl: TerrainExtension "experimental"; TerrainLayer rendered correctly on GlobeView only from 9.4 (Sept 2026),
     "Support for TerrainLayer and TerrainExtension is experimental" (globe-view page; whats-new).
   - VL.Globe (0.2.0-alpha): terrain under every pass; labels, buildings and the camera centre on the ground; hillshade.
3. **Vector tiles styled by a MapLibre style document.**
   - deck.gl: MVTLayer is styled through GeoJsonLayer props; the page describes no style document (mvt page).
   - VL.Globe: draws MapLibre styles (Liberty by default), measured against 409 MapLibre render-test fixtures (329 pass),
     with a style editor.
4. **Labels.**
   - deck.gl: TextLayer defaults to ASCII 32-128 (`characterSet`) and Monaco; its page names no collision handling
     (text page); collision is a separate extension and is approximate (collision page).
   - VL.Globe: LabelStyle and IconStyle use the basemap's symbol placement (collision, along lines, hidden behind
     terrain) and the machine's fonts with CJK.
5. **One draw order with the basemap.**
   - deck.gl over MapLibre is two engines, interleaved through `beforeId` (maplibre page).
   - VL.Globe: one engine; every layer in Input order; Slot on Hillshade.
6. **Masking and heatmap on the globe are open in deck.gl too.** "Masking is not supported in GlobeView" (mask page), and
   HeatmapLayer/ContourLayer "do not work in this view" (globe-view page). Neither is an advantage yet, but whoever builds
   them first on a globe has them alone.
7. **Animation needs no machinery.** deck.gl asks the app to "update the layers' props on every frame" (animations
   page). vvvv evaluates every frame and time is a pin. What is missing is the GPU side (A4, A5), not the driver.

---

## D. Open questions for the maintainer

**D1. How does data enter the new layer kinds?** There are three candidates, and they can mix:

- (a) **NTS features + attribute-name style nodes**: today's FeatureLayer, kepler.gl's "colour by field".
  - For: the family's readers feed it; Pick returns the Feature.
  - Against: everything goes through geojson-vt tiling, so any change re-tiles. That rules out per-frame data,
    transitions and live filters at size.
- (b) **vvvv spreads per channel**: `Spread<Vector2> Positions`, `Spread<Color4> Colors`, `Spread<float> Sizes`.
  - This is exactly deck.gl's binary-attribute fast path ("instead of `getPosition`, we supply a
    `data.attributes.getPosition`", performance page), and vvvv's own idiom (instancing takes spreads).
  - Uploaded as instance buffers, not tiled: cheap to change every frame.
  - Against: no attributes to pick by name. Pick returns an index, as deck.gl's `info.index` does.
- (c) **Both**: (a) for GIS data that changes rarely (polygons, labels), and (b) for the deck.gl-style instanced kinds.
  Points, arcs, columns, trips, point clouds and meshes would take spreads, with a `ToChannels` helper from features.
  - Recommendation: (c). It is deck.gl's own split, primitive layers on attributes and composite layers on objects, and
    it gives C (live data, animation) a path that does not re-tile.

**D2. Altitude.** Z is dropped by decision (3b, "Z placement left to the 3D layer kinds"). Arcs, 3D paths, flights and
point clouds are exactly those kinds. Does the instanced path take `Vector3` (lon, lat, metres) with a Height Reference
per layer (Sea Level / Ground), as GlobePositionComponent and CesiumJS's HeightReference (CLAMP_TO_GROUND,
RELATIVE_TO_GROUND, ...: https://cesium.com/learn/cesiumjs/ref-doc/global.html#HeightReference) do?

**D3. Time.** Two models:
- deck.gl: a float per vertex or feature, plus a playhead uniform (TripsLayer, DataFilterExtension's soft range).
- CesiumJS: sampled positions interpolated on the CPU against a clock.

A `Time` channel on the instanced layers plus a `Filter Range` / `Current Time` pin would serve playback, trails and
fading in one mechanism. Timestamps must be relative: 32-bit floats cannot hold epoch seconds (trips page). Which unit,
and who owns the clock (the patch, surely)?

**D4. GPU filtering.** Is "filter without rebuild" wanted for FeatureLayer too? That means one or more float attributes
per feature carried into the tile buckets and a range in the shader. It is the same plumbing as highlight (D5). Or is
it only wanted on the instanced path?

**D5. Highlight.** Pick already finds the feature. Drawing it highlighted needs a stable feature id in the GPU vertices
(MapLibre's feature-state, deck.gl's picking colour or `highlightedFeatureId`). Should it be a `Highlight` input on
FeatureLayer (a Feature or an id), or a separate overlay layer drawing the picked geometry again? The overlay is cheap
and needs no engine change.

**D6. Transitions.** Per-feature tweening (old value to new, on the GPU) is deck.gl's signature. In vvvv a user can tween
a spread themselves (Damper over a spread), and with (b) the cost is one upload a frame. Is a built-in `Transition` worth
it, or is "spreads + vvvv's own filters" the vvvv answer?

**D7. Units.** Keep "screen pixels only" for markers (decided), and add metres where the thing has a ground size: column
radius, hexbin radius, heatmap radius, path width? deck.gl defaults Scatterplot and Path to metres and Icon and Text to
pixels.

**D8. Scales and legend.**
- Add quantile, jenks and sqrt/log to StyleByValue, or make a separate `Classify` node that outputs breaks?
- The breaks would feed StyleByValue and a legend at once (deck.gl's `onSetColorDomain`).

**D9. 3D Tiles.** Inside VL.Globe or a sibling package (as GeoTIFF was set apart)? It is the format that brings Google
photorealistic tiles and city models onto any 3D globe. In deck.gl it is one layer over loaders.gl. A .NET reader for
3D Tiles is not surveyed here **[unverified]**: that would be the first research step.

**D10. Order.** A proposal, for discussion:
1. Highlight (overlay) and Classify/legend outputs: small, and they improve everything already built.
2. The instanced path with Z: points in metres, columns, arcs.
3. The time/filter channel and trips.
4. Aggregation: H3/hexbin on the CPU into columns or polygons first, then the heatmap.
5. 3D Tiles as its own research.
