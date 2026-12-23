# VL.Globe as a data-visualisation globe - survey, positioning, plan (draft, 2026-12-23)

The user, 2026-12-23: VL.Globe should support "like deck.gl" rich data visualisation; start from the basics
(every NetTopologySuite geometry shows), then bring in GeoTIFF, then deck.gl-style polygons, columns and the rest:
"我们的定位就是一个数据可视化的，那么就要想办法把数据可视化做得更加便利、更加方便，功能更加强大". Research first,
then agree the positioning, then a node design per step, approved before it is built (decided with `/grill-me`).

The cited surveys behind this page:
- [research/DATAVIZ-LAYERS.md](research/DATAVIZ-LAYERS.md) - deck.gl, kepler.gl, ArcGIS, CesiumJS, MapLibre: layer kinds,
  visual channels, scales and ramps (29 primary pages).
- [research/GEOTIFF.md](research/GEOTIFF.md) - what a GeoTIFF/COG holds, how OpenLayers/deck.gl/QGIS show it, .NET readers.
- [research/SHAPE-COVERAGE.md](research/SHAPE-COVERAGE.md) - which NTS geometries VL.Globe's Geometry/FeatureLayer draw today.

## 1. What the surveys say, in short

**Layer kinds.** deck.gl has four modules: Core 13, Aggregation 5, Geo 13, Mesh 2. Every layer takes `data` plus per-object
accessors (`getPosition`, `getElevation`, `getFillColor` ...). kepler.gl has 16 layer types, each with "visual channels"
(colour, size, height by a field), and every channel has a scale:
- colour: quantize, quantile, jenks, custom, or ordinal for categories;
- radius: sqrt;
- height: linear, sqrt or log.

ArcGIS has renderers (unique values, class breaks, heatmap) plus visual variables (colour, size, rotation, opacity).
CesiumJS offers primitives only: no aggregation and no heatmap.

The encodings every library shares:
- colour by value or category;
- size and width by value;
- extrusion by value;
- icons and labels;
- tiles and terrain.

The layer kinds deck.gl, kepler.gl and ArcGIS all have:
- columns;
- arcs (great circle, height, tilt);
- hexbin/grid aggregation (colour and height);
- heatmap;
- trips with a time playhead;
- points sized in metres or pixels.

**The gap.** deck.gl's GlobeView is "experimental":
- "No high-precision rendering at high zoom levels (> 12)";
- "Features at the city-block scale may not be rendered accurately";
- HeatmapLayer and ContourLayer "do not work in this view".

A globe that holds at street level is the one thing VL.Globe already is (its standard since 2026-11-09). Running the common
layer kinds on it is not done by deck.gl itself. On a tilted globe the heatmap kernel must be in metres or pixels; both
libraries use pixels.

**GeoTIFF.** OpenLayers, deck.gl-raster and maplibre-cog-protocol all upload the raw values and do range, colour ramp and
nodata in the shader. A file in another projection is reprojected one of three ways:
- by formula, for 4326 and 3857;
- through a triangle mesh whose corners are reprojected on the CPU (deck.gl-raster), for any projection;
- not at all (maplibre-cog-protocol refuses anything that is not 3857).

Reader: BitMiracle.LibTiff.NET 2.4.660 (BSD, managed, 45.6 M downloads); the georeferencing tags we read ourselves.
GDAL (MaxRev 3.13.4, 45 MB, PROJ 9.9) only if needed. Its risk, unverified: two PROJ versions in one vvvv process with VL.PROJ's 9.5.
No vvvv package reads GeoTIFF today.

**Our own shapes today.** Most geometry kinds are drawn, but the tests cover only small squares, lines and points.
- Likely crash: an empty Point inside a collection.
- Silent errors:
  - the SRID is never read (3857 metres are taken as degrees; VL.Mapsui checks it);
  - invalid polygons are skipped without a message;
  - polygons crossing 180° or containing a pole are filled wrong;
  - Z is dropped.
- Missing: points other than circles, labels, icons, a point size. VL.Mapsui has LabelStyle, SymbolStyle, image symbols
  and StyleByGeometry; our ROADMAP item 4 plans them.
- Cost: every frame walks every coordinate to detect a change.

## 2. Positioning - three directions (to be decided)

| | A. deck.gl's layers on a street-level globe | B. a GIS viewer inside vvvv | C. data art / installations |
|---|---|---|---|
| who | anyone visualising geodata in vvvv | analysts bringing files (GeoTIFF, shapefile ...) | vvvv's own crowd: exhibitions, media art, live data |
| the core | layer kinds as nodes, GPU, accurate at street level | formats, CRS, classification, legends | animation, time, transitions, live streams, look |
| measure of done | the common layer kinds of section 1 | the files a GIS user has open | a striking piece built in an afternoon |
| risk | many layers, thin each | competes with QGIS | GIS correctness traded for effect |

A recommendation, for discussion: **A as the product, B's data inputs as its feed, C as the reason it lives in vvvv**
(time and animation are first-class, because vvvv users patch them).

## 3. A phased plan (to be decided)

0. **Foundation** - correctness first, then the encodings every library shares:
   - one test per NTS geometry type, the empty-point crash, SRID checked as VL.Mapsui does, invalid geometry reported;
   - shapes across 180°/poles;
   - `SymbolStyle` / `LabelStyle` / point size, shaped as VL.Mapsui's;
   - classification scales (quantile, natural breaks) and a legend output.
1. **Raster data** - `GeoTIFF` for a local file in 4326/3857, colour images and single bands with a ramp, range and nodata
   in GlobeVector's raster pass; then any EPSG via VL.PROJ and the mesh; then large files and COG.
2. **The common layer kinds** - columns, arcs, hexbin/grid aggregation, heatmap, trips with a time playhead.
3. **Advanced** - H3/S2 cells, contours, point clouds, glTF instanced per feature, 3D Tiles.

Each step: a node design (pins, order, defaults, what it draws, the help patch) put to the user, built after their OK.

## 3a. Decided, round 1 (the user, 2026-12-23)

| question | decision |
|---|---|
| positioning | **A**: deck.gl's layer kinds on a street-level globe. B's data readers feed it. C's time and animation are first-class, because vvvv users patch them |
| first user | vvvv creators (exhibitions, media art): defaults that look good and need no GIS terms; GIS correctness kept |
| data size | no target number. The core is the GPU path we already have, so that larger data still runs smoothly; point clouds and trips later |
| order | foundation first: full support of the family's Geometry, GeoJSON and Feature, everything MapLibre and any GIS supports; then the common layer kinds |
| GeoTIFF | later, perhaps a package of its own with professional tooling, not inside VL.Globe |
| these documents | committed |

## 3b. Decided, round 2 (the user, 2026-12-23)

The family's producers (FromGeoJSON, GeoJSONReader (Reactive), the NTS geometry nodes, Reproject, Densify (Geodesic),
VL.OpenStreetMap's Overpass/ReadOSM) all hand out NTS `Feature` / `Geometry` of the same NetTopologySuite 2.6.0 that
VL.Globe takes, so FromGeoJSON links into FeatureLayer as it is.

| question | decision |
|---|---|
| style nodes (symbol, image symbol, label, by geometry, line dash/cap/join) | **not a copy of VL.Mapsui's**: designed for our needs after MapLibre's (or another library's) definitions, each difference from VL.Mapsui listed and argued |
| SRID | as VL.Mapsui: 0 and 4326 are lon/lat, 3857 converted inside, any other refused on the node and in Error Message ("connect Reproject to 4326" in the tooltip); no silent reprojection |
| what cannot be drawn | reported, never fixed silently (invalid polygons counted in Error Message); a test per geometry kind (Multi*, nested collections, holes, Z, empty); the empty-point crash fixed |
| Z | dropped, every shape on the ground, said in the tooltip; heights through Extrusion; Z placement left to the 3D layer kinds |
| labels and icons | through the engine's existing symbol placement (screen-facing, collision, hidden behind terrain), as the basemap's |
| GeoJSON | a help patch FromGeoJSON -> FeatureLayer; VL.Globe depends on VL.NetTopologySuite.GeoJSON 0.0.4-alpha |

## 4. The open design question under everything: how data enters a layer

- **deck.gl:** `data` plus accessors.
- **kepler.gl:** a table plus "colour by field X".
- **VL.Globe today:** a FeatureLayer of NTS features, with a style node (`StyleByValue`) naming an attribute.
- **vvvv's own idiom:** spreads, one per channel (Stride's instancing takes a Spread of transforms).

Which one, or which mix, decides every layer node of steps 1-3, so it is asked first.
