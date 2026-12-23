# Data-visualisation layer kinds: deck.gl, kepler.gl, ArcGIS, Cesium, MapLibre/Mapbox — a survey for VL.Globe

Date: 2026-12-23. 29 page reads (web, primary documentation and kepler.gl source). The quotes are the WebFetch extractor's
rendering of each page. Short quoted phrases are verbatim, and a few longer items are close paraphrases of the page.
**[unverified]** marks anything the pages read here did not say, which I give from memory or inference.

---

## 1. deck.gl

### 1.1 The catalogue (https://deck.gl/docs/api-reference/layers)

The page lists the layer names under four modules:

- **Core**: "a group of generic-purpose layers, intended to represent the building blocks for all data visualizations."
  ArcLayer, BitmapLayer, ColumnLayer, GeoJsonLayer, GridCellLayer, IconLayer, LineLayer, PathLayer, PointCloudLayer,
  PolygonLayer, ScatterplotLayer, SolidPolygonLayer, TextLayer
- **Aggregation**: "layers that aggregate the input data and visualize them in alternative representations".
  ContourLayer, GridLayer, HeatmapLayer, HexagonLayer, ScreenGridLayer
- **Geo**: "collects layers that specifically target geospatial visualization use cases".
  A5Layer, GeohashLayer, GreatCircleLayer, H3ClusterLayer, H3HexagonLayer, MVTLayer, QuadkeyLayer, S2Layer,
  TerrainLayer, TileLayer, Tile3DLayer, TripsLayer, WMSLayer
- **Mesh**: "visualize 3D models, with experimental support for scenegraph in the glTF format."
  SimpleMeshLayer, ScenegraphLayer

The input model is the same for every layer: `data` (an array of any objects) plus **accessors**, functions or constants
per object (`getPosition`, `getFillColor`, `getElevation`, ...). Most accessors are "Transition-enabled" (animated
interpolation when values change).

### 1.2 Each layer: what it draws, its input, 2D/3D, notable options

| layer | draws (quote) | input accessors | 2D/3D | notable options (default) |
|---|---|---|---|---|
| **ScatterplotLayer** | "renders circles at given coordinates" | getPosition, getRadius (1), getFillColor, getLineColor, getLineWidth | flat discs (option `billboard` faces camera) | radiusUnits ('meters'), radiusScale, radiusMinPixels, stroked (false), filled (true), billboard (false), antialiasing (true) — https://deck.gl/docs/api-reference/layers/scatterplot-layer |
| **ColumnLayer** | "renders extruded cylinders (tessellated regular polygons) at given coordinates" | getPosition (optional z = bottom elevation), getFillColor, getLineColor, getElevation (1000, metres), getLineWidth | 3D (extruded true by default) | diskResolution (20), radius (1000), angle, vertices (custom shape), offset, coverage (1), elevationScale (1), extruded (true), wireframe, flatShading, radiusUnits ('meters'), material (true). "It is the primitive layer rendered by HexagonLayer after aggregation" — https://deck.gl/docs/api-reference/layers/column-layer |
| **GridCellLayer** | square columns (the GridLayer's primitive) [description not read] | — | 3D | — |
| **ArcLayer** | "renders raised arcs joining pairs of source and target coordinates" | getSourcePosition, getTargetPosition, getSourceColor, getTargetColor (gradient along the arc), getWidth, getHeight (1; "0 flattens"), getTilt (−90..90°, "helps separate arcs that share the same endpoints") | 3D | greatCircle (false; "shortest path over the Earth's surface", LNGLAT only), numSegments (50), widthUnits ('pixels'), widthScale, widthMinPixels — https://deck.gl/docs/api-reference/layers/arc-layer |
| **LineLayer** | straight segments between source and target [page not read] | getSourcePosition, getTargetPosition, getColor, getWidth [unverified] | flat | — |
| **PathLayer** | polylines [page not read] | getPath, getColor, getWidth [unverified] | flat or 3D path | widthUnits, capRounded, jointRounded, billboard [unverified] |
| **PolygonLayer / SolidPolygonLayer** | polygons, optionally extruded [page not read] | getPolygon, getFillColor, getLineColor, getElevation | 2D or 3D | extruded, wireframe, elevationScale (as GeoJsonLayer) |
| **GeoJsonLayer** | renders "GeoJSON formatted data as polygons, lines and points" (composite) | getFillColor, getLineColor, getElevation (1000), getPointRadius, getLineWidth | 2D/3D | Sub-layers: polygons → SolidPolygonLayer + PathLayer outlines ("only when `stroked` is true and `extruded` is false"); lines → PathLayer; points by `pointType` `circle` / `icon` / `text`, combinable (`'icon+text'`). filled, stroked (true), extruded (false), wireframe, elevationScale, lineWidthUnits / pointRadiusUnits ('meters') — https://deck.gl/docs/api-reference/layers/geojson-layer |
| **IconLayer / TextLayer** | icons / text labels at points [pages not read] | getPosition, getIcon / getText, getSize, getColor | billboarded | — |
| **BitmapLayer** | one image on a lon/lat bounds [page not read] | image, bounds | flat | — |
| **PointCloudLayer** | "renders a point cloud with 3D positions, normals and colors" | getPosition, getNormal ([0,0,1]), getColor | 3D | sizeUnits ('pixels'), pointSize (10), material (true); the page refers to loaders.gl's `LASLoader` for LAS/LAZ — https://deck.gl/docs/api-reference/layers/point-cloud-layer |
| **HexagonLayer** | "aggregates data into a hexagon-based heatmap" | getPosition, getColorWeight, getElevationWeight | 2D, or 3D columns with `extruded` | **gpuAggregation (true)**, with a CPU fallback "if `getColorValue`, `getElevationValue`, or `hexagonAggregator` is set"; radius (1000 m, pointy-topped, d3-hexbin); colorAggregation / elevationAggregation ('SUM'; SUM, MEAN, MIN, MAX, COUNT); extruded (false); coverage (1); elevationScale (1); elevationRange ([0,1000]); elevationScaleType ('linear' / quantile); **colorRange (ColorBrewer 6-class YlOrRd)**; **colorScaleType ('quantize'; linear, quantize, quantile, ordinal)**; colorDomain (auto min..max); upper/lowerPercentile. Quantile/ordinal scales and percentiles "require reading aggregated values from the GPU to the CPU" — https://deck.gl/docs/api-reference/aggregation-layers/hexagon-layer |
| **GridLayer** | "aggregates data into a grid-based heatmap" | getPosition, getColorWeight, getElevationWeight | 3D (extruded true) | cellSize (1000 m), gpuAggregation (true), colorScaleType ('quantize'; linear, quantile, ordinal), elevationScale, colorRange (YlOrRd 6), color/elevationAggregation ('SUM') — https://deck.gl/docs/api-reference/aggregation-layers/grid-layer |
| **ScreenGridLayer** | "aggregates data into histogram bins in screen space" | getPosition, getWeight | 2D screen overlay | cellSizePixels (100), cellMarginPixels (2), colorRange (YlOrRd 6), colorScaleType ('linear' or 'quantize'), gpuAggregation (true), aggregation ('SUM'). The page says nothing on pitch or globe — https://deck.gl/docs/api-reference/aggregation-layers/screen-grid-layer |
| **HeatmapLayer** | "internally implements Gaussian Kernel Density Estimation to render heatmaps" | getPosition, getWeight (1) | 2D | radiusPixels (30, **screen pixels**), colorRange (YlOrRd 6), intensity (1), threshold (0.05), colorDomain, aggregation (SUM / MEAN), weightsTextureSize (2048), debounceTimeout (500 ms: viewport changes in this interval do not re-aggregate). GPU aggregation; iOS Safari falls back to an 8-bit mode — https://deck.gl/docs/api-reference/aggregation-layers/heatmap-layer |
| **ContourLayer** | bins points into cells, then "Marching Squares" for isolines or isobands | getPosition, getWeight | 2D | cellSize (1000 m); contours ([{threshold: 1}]): a number = isoline, [lo, hi] = isoband, color, strokeWidth, zIndex; gpuAggregation (true); aggregation; zOffset (0.005) — https://deck.gl/docs/api-reference/aggregation-layers/contour-layer |
| **TripsLayer** | "renders animated paths that represent vehicle trips" (extends PathLayer) | getPath, getTimestamps (one per vertex), plus PathLayer's getColor / getWidth | 2D/3D path | currentTime (0, "the playhead of the animation"), trailLength (120), fadeTrail (true) — https://deck.gl/docs/api-reference/geo-layers/trips-layer |
| **H3HexagonLayer** | "renders hexagons from the H3 geospatial indexing system" | getHexagon (H3 index; "All hexagons in one layer must share the same resolution") | 2D/3D | highPrecision ('auto'), coverage; inherits "all Base Layer, CompositeLayer, and PolygonLayer properties" (hence extruded / getElevation) — https://deck.gl/docs/api-reference/geo-layers/h3-hexagon-layer |
| **S2Layer, GeohashLayer, QuadkeyLayer, A5Layer, H3ClusterLayer** | cells of the named index systems [pages not read] | getS2Token / getGeohash / getQuadkey ... [unverified] | 2D/3D (polygon based) | — |
| **GreatCircleLayer** | great-circle lines; the GlobeView page recommends it "For true shortest-distance lines on the globe" | as ArcLayer [unverified] | flat on the surface | — |
| **TileLayer / MVTLayer / WMSLayer** | XYZ raster / vector tiles / WMS [pages not read] | URL template, renderSubLayers | 2D | — |
| **TerrainLayer** | a terrain mesh from elevation tiles [page not read] | elevationData, texture, elevationDecoder [unverified] | 3D | — |
| **Tile3DLayer** | "renders 3d tiles data formatted according to the 3D Tiles Specification" and ESRI I3S | data = tileset JSON or I3S URL | 3D | b3dm/i3dm tiles → ScenegraphLayer, pnts → PointCloudLayer, I3S mesh pyramids → SimpleMeshLayer; pointSize, getPointColor, loader (Tiles3DLoader / CesiumIonLoader / I3SLoader); a Google 3D Tiles example — https://deck.gl/docs/api-reference/geo-layers/tile-3d-layer |
| **SimpleMeshLayer** | "renders a number of instances of an arbitrary 3D geometry" | getPosition, getColor, getOrientation ([pitch, yaw, roll]°), getScale ([1,1,1]), getTranslation, getTransformMatrix | 3D instanced | mesh, texture, sizeScale, wireframe, material — https://deck.gl/docs/api-reference/mesh-layers/simple-mesh-layer |
| **ScenegraphLayer** | instanced glTF scenes ("experimental support for scenegraph in the glTF format") [page not read] | as SimpleMeshLayer | 3D | — |

### 1.3 deck.gl's GlobeView (https://deck.gl/docs/api-reference/core/globe-view)

- **Experimental**: "This class is experimental, which means it does not provide the compatibility and stability" (the rest of the sentence was not captured).
- Limitations, verbatim:
  - "No high-precision rendering at high zoom levels (> 12)."
  - "Features at the city-block scale may not be rendered accurately."
  - "Only supports `'lnglat'` (the default value of the `coordinateSystem` prop)."
  - "Support for `TileLayer` and `MVTLayer` is experimental."
  - "These layers currently do not work in this view:" "Aggregation layers: `HeatmapLayer`, `ContourLayer`"
  - "Support for `TerrainLayer` and TerrainExtension is experimental."
  - "MaskExtension is not supported in this view."
- Flat features are tessellated into the sphere (`resolution`, default 10°). "the warped edges still correspond to straight lines in the Mercator projection", so for true great circles use GreatCircleLayer.

**For VL.Globe this is the key positioning fact.** deck.gl's globe is experimental, imprecise above zoom 12 and at city-block scale, and runs no heatmap or contour layers. VL.Globe's stated standard is "street level, not country level", with camera-relative double precision. So "deck.gl's layer kinds on a globe that holds at street level" is a gap that is really open, at least in deck.gl.

---

## 2. kepler.gl

### 2.1 Layer types (https://docs.kepler.gl/docs/user-guides/c-types-of-layers)

| layer | description (quote) | input |
|---|---|---|
| Point | "draw points for a given event or object based on its location - latitude and longitude." | lat, lng |
| Arc | "draw an arc between two points." | two lat/lng pairs |
| Line | "the 2D version of arc layers." | two lat/lng pairs |
| Hexbin | "aggregates points into hexagons." | points |
| Heatmap | "a graphical representation of data in which data values are represented as colors." | points |
| Cluster | "visualize aggregated data based on a geospatial radius." | points |
| Icon | "a type of point layer." | point + icon field |
| Grid | "similar to heatmaps." | points |
| GeoJSON | "can display either paths, polygons or points." | geometry column |
| H3 | "visualize spatial data using H3 Hexagonal Hierarchical Spatial Index." | `hex_id` |
| S2 | (heading only) | S2 token |
| Vector Tile | "visualize very large datasets through MVTs" | tile URL (MVT / pmtiles) |
| Raster Tile (experimental) | "show satellite and aerial imagery." | pmtiles / COG via STAC |
| WMS (experimental) | "render raster tiles from OGC WMS servers." | URL + layer |
| Flow (experimental) | "visualize movement between locations as aggregated origin-destination flows." | source/target lat-lng or H3, optional count |
| 3D Tile (experimental) | "render photogrammetry meshes, buildings, terrain and other 3D content…" | OGC 3D Tiles / I3S |

(A Trip layer exists in kepler.gl; the page read here does not list it. **[unverified]**)

### 2.2 Visual channels (https://docs.kepler.gl/docs/user-guides/d-layer-attributes)

- "Color/Color based on: Choose the color of your layer or assign color based on a field from your dataset(s)."
- "Radius/Radius based on", "Stroke width/stroke width based on", "Height based on: Assign grid square height based on a field from your dataset."
- Palettes: "Predefined palettes are either Uber or ColorBrewer colors."
- The user guide names only "quantile or quantized color scale".

### 2.3 Scales in kepler.gl's source (https://raw.githubusercontent.com/keplergl/kepler.gl/master/src/constants/src/default-settings.ts)

`SCALE_TYPES`: ordinal, quantile, quantize, **jenks**, linear, sqrt, log, threshold, custom, customOrdinal, point.
`CHANNEL_SCALES`: color, radius, size, colorAggr, sizeAggr, angle, pattern.
`DEFAULT_LAYER_COLOR_PALETTE = 'Global Warming'`.

Which scale each channel allows, by field type (the extractor resolved FIELD_OPTS):

| field type | color | radius | size (height, width) |
|---|---|---|---|
| string / boolean / date | ordinal, customOrdinal | point | point |
| real / timestamp | quantize, quantile, jenks, custom | sqrt | linear, sqrt, log |
| integer | quantize, quantile, jenks, custom, customOrdinal | sqrt | linear, sqrt, log |

So kepler.gl's rule is: **colour is classed** (quantize = equal interval, quantile, jenks = natural breaks, custom
breaks) or **ordinal for categories**. **Radius is sqrt** (area proportional to value, the cartographic rule).
**Size/height is linear, sqrt or log.**

---

## 3. Other libraries, briefly

### 3.1 ArcGIS Maps SDK for JavaScript

- Data-driven styles (https://developers.arcgis.com/javascript/latest/visualization/data-driven-styles/): Unique types
  ("visualize data by categories"), Class breaks ("classify data by discrete numeric ranges"), Visual variables, Time,
  Multivariate, Predominance, Dot density, Charts, Relationship ("a blend of two color ramps"), Smart Mapping.
- Visual variables (…/visual-variables/): **color** ("overrides the color of a symbol", continuous ramp, ≥ 2 stops),
  **size** ("does not apply to renderers with fill symbols"), **rotation**, **opacity**. Its support table has the
  footnote: "Size variable creators not supported in 3D."
- Class breaks (…/class-breaks/): "There are several classification methods ... but defining class breaks in code
  typically involves manual classification." The page names no methods. Natural breaks, equal interval, quantile and
  standard deviation in the classBreaks smart-mapping API are **[unverified]**.
- 3D points (…/3d-visualization/visualizing-points-3d/): glTF models through ObjectSymbol3DLayer; size visual variables
  with `axis: "height"` / `"width-and-depth"` and a `valueUnit` (real-world size). Primitive object symbols (cylinder,
  cone, cube, sphere), extruded polygons via ExtrudeSymbol3DLayer, point cloud and voxel layers are **[unverified]**
  (the pages read here do not name them).
- HeatmapRenderer page: the fetch returned an empty page (JS-rendered), so its 3D support is **[unverified]**.

### 3.2 CesiumJS (https://cesium.com/learn/cesiumjs/ref-doc/Entity.html)

The entity graphics types are billboard, box, corridor, cylinder, ellipse, ellipsoid, label, model, tileset, path (a
trail over time), plane, point, polygon, polyline, polylineVolume, rectangle and wall. Cesium has **geometry primitives,
not data-vis layers**: no aggregation, heatmap or hexbin is built in **[from memory: the pages read here list none]**.
Data-driven styling lives in 3D Tiles styling expressions **[unverified]**.

### 3.3 MapLibre / Mapbox GL

- MapLibre layer types (https://maplibre.org/maplibre-style-spec/layers/): background, fill, line, symbol, raster,
  circle, heatmap, fill-extrusion ("An extruded (3D) polygon."), hillshade, color-relief.
  - heatmap: `heatmap-radius` "Radius of influence of one heatmap point in pixels." (screen pixels), heatmap-weight,
    heatmap-intensity, `heatmap-color` driven by `["heatmap-density"]`.
  - fill-extrusion: height and base in metres, colour.
  - circle: radius in pixels, `circle-pitch-alignment` map / viewport (default viewport).
- Globe: "Globe View or Globe Projection was released as part of MapLibre GL JS 5.0.0" (January 2025); "not yet
  available for MapLibre Native" (https://maplibre.org/roadmap/maplibre-gl-js/globe-view). The page lists no layer
  limitations. Mapbox GL JS globe guide limitations: "Globe does not support the deprecated sky layer.", "Panning is
  limited by the poles." (https://docs.mapbox.com/mapbox-gl-js/guides/globe.md). A search summary attributes to the old
  Mapbox Android 10.0.0 docs this list of layers unsupported on globe: circle, custom, fill extrusion, heatmap, location
  indicator. Whether every MapLibre 5 layer type, heatmap included, works on globe is **[unverified]**.
- MapLibre has no aggregation (hexbin, grid), arcs, columns or trips. Its data-driven styling is the expression language
  (`interpolate`, `step`, `match`), which VL.Globe already partly implements for VectorTiles.

---

## 4. Visual encoding × library

✓ = built-in layer or channel; ~ = possible by composition or partially; — = absent; ? = not verified here.

| encoding / layer kind | deck.gl | kepler.gl | ArcGIS JS | CesiumJS | MapLibre | VL.Globe today |
|---|---|---|---|---|---|---|
| Fill colour by attribute (choropleth) | ✓ accessor | ✓ colour channel | ✓ class breaks / unique / colour VV | ~ (per entity / 3D Tiles style) | ✓ expressions | ✓ StyleByValue / StyleByCategory |
| Point symbol, size by value | ✓ Scatterplot getRadius | ✓ radius (sqrt) | ✓ size VV | ✓ point / billboard | ✓ circle | ~ (FeatureLayer points) |
| Polygon extrusion by attribute | ✓ getElevation | ✓ height | ✓ extrude ? | ✓ polygon extrudedHeight ? | ✓ fill-extrusion | ✓ Extrusion |
| Columns / 3D bars at points | ✓ ColumnLayer | ~ (grid / hex height) | ✓ object symbols ? | ✓ cylinder / box | — | — |
| Arcs (OD flows) | ✓ ArcLayer, GreatCircle | ✓ Arc, Line, Flow | ? | ~ polyline arcType | — | — (great-circle HowTo only) |
| Lines / paths by attribute | ✓ Path / Line | ✓ | ✓ | ✓ polyline | ✓ line | ✓ |
| Heatmap (KDE) | ✓ (not on globe) | ✓ | ✓ HeatmapRenderer (3D ?) | — | ✓ | — |
| Hexbin aggregation | ✓ HexagonLayer (GPU) | ✓ | ~ (binning ?) | — | — | — |
| Square grid aggregation | ✓ Grid / ScreenGrid | ✓ Grid | ~ | — | — | — |
| Contours from points | ✓ ContourLayer (not on globe) | — | — | — | — | — |
| Index cells (H3 / S2 / quadkey) | ✓ | ✓ H3, S2 | — ? | — | — | — |
| Animated trips / time | ✓ TripsLayer | ✓ Trip ? / time filter | ✓ Time styles | ✓ path + clock | — | — |
| Point clouds | ✓ PointCloud | ~ (3D Tiles) | ✓ ? | ✓ (pnts) | — | — |
| Instanced 3D models | ✓ SimpleMesh / Scenegraph | — | ✓ glTF symbols | ✓ model | — | ~ (Scene + GlobePositionComponent) |
| 3D Tiles / I3S | ✓ Tile3DLayer | ✓ (exp.) | ✓ | ✓ native | — | — |
| Icons / text | ✓ | ✓ Icon | ✓ | ✓ billboard / label | ✓ symbol | ✓ labels (vector tiles) |
| Terrain | ✓ (globe: exp.) | — | ✓ | ✓ | ✓ | ✓ (0.2) |
| Opacity / rotation channels | ✓ accessors | ~ | ✓ VV | ~ | ✓ | ? |

**Most common (present in ≥ 4 of the 5):** colour by attribute; point size by value; polygon extrusion; lines;
icons/text; terrain. **Common in the data-vis tools (deck.gl, kepler.gl, ArcGIS):** heatmap, hexbin/grid
aggregation, arcs, time/trips, point clouds, 3D Tiles. **Specific to deck.gl:** contours, ScreenGrid, columns as a
first-class layer, arc tilt.

---

## 5. Classification scales and colour ramps

- **deck.gl**: every aggregation layer defaults `colorRange` to **ColorBrewer 6-class YlOrRd**. Scale types are
  `quantize` (default for Hexagon / Grid), `quantile`, `linear`, `ordinal`; elevation uses `linear` or `quantile`. Domain
  is auto min..max, and percentile cut-offs exist. Quantile and ordinal on GPU-aggregated data cost a GPU→CPU readback.
- **kepler.gl**: quantize, quantile, **jenks (natural breaks)**, custom thresholds and ordinal for colour; sqrt for
  radius; linear / sqrt / log for size. Palettes are "Uber or ColorBrewer colors", default 'Global Warming'.
- **ArcGIS**: class breaks, mostly "manual classification" in code; smart-mapping generates them (method list
  **[unverified]**). Its guidance: light colours for small values, dark for large, on light basemaps.
- **MapLibre**: no classifier. The author writes `step` (classed) or `interpolate` (continuous: linear, exponential,
  cubic-bezier) expressions with explicit stops.
- **viridis**: none of the pages read here names viridis as a default. That deck.gl's / kepler.gl's palette sets include
  viridis-like ramps is **[unverified]**. ColorBrewer is the one ramp family confirmed in two libraries' docs.

A synthesis for VL.Globe: the canonical set is **quantize (equal interval), quantile, natural breaks (jenks), manual
breaks, ordinal (categories)**, plus **linear / sqrt / log** for continuous size. Ship ColorBrewer ramps (sequential,
diverging, qualitative) and viridis (perceptually uniform, colour-blind safe) as named palettes.

---

## 6. Suggested grouping for a roadmap

- **Foundation** (every library has these; VL.Globe has most): fill/line/point FeatureLayer with colour, width, size and
  opacity by attribute (StyleByValue / StyleByCategory, with the classifiers in §5 and legends); polygon extrusion by
  attribute; icons/labels at points; raster/vector tiles; terrain.
- **Common data-vis** (deck.gl + kepler.gl + ArcGIS all have them; the deck.gl picture): **ColumnLayer** (3D bars at
  points), **ArcLayer** with great circles (height, tilt, two-colour gradient), **HexagonLayer / GridLayer**
  aggregation (count/sum/mean → colour + height), **HeatmapLayer** (KDE, colour ramp), **Path/Trips** with a time
  playhead, **ScatterplotLayer** sized in metres or pixels.
- **Advanced**: H3/S2 cells, contours/isobands, point clouds (LAS), instanced glTF meshes per feature, 3D Tiles / I3S,
  ScreenGrid, flow aggregation.

## 7. Surprises

1. deck.gl's GlobeView is experimental: no precision above zoom 12, and no Heatmap or Contour layers on the globe.
2. deck.gl's HeatmapLayer and MapLibre's heatmap both size the kernel in **screen pixels** (radiusPixels,
   heatmap-radius), so on a tilted 3D globe the meaning of a "radius" needs a design decision (metres vs pixels).
3. Quantile and ordinal colour scales on GPU-aggregated data force a GPU→CPU readback in deck.gl.
4. kepler.gl defaults radius to **sqrt**, and its source has jenks, which its user guide does not mention.
5. ArcGIS: "Size variable creators not supported in 3D."
6. CesiumJS, the closest 3D-globe peer, has no aggregation or heatmap layers at all.
