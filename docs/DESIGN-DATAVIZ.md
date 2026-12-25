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
| what cannot be drawn | reported, never fixed silently. **Revised the same day (Q9):** invalid geometries are drawn as they are and counted ("N of M invalid: drawn as they are, may look wrong"; in the log since 2026-12-25, section 5a), as MapLibre and QGIS draw them - Natural Earth's own USA and Sudan are self-crossing and were dropped; a NaN coordinate is not drawn; a test per geometry kind (Multi*, nested collections, holes, Z, empty); the empty-point crash fixed |
| Z | dropped, every shape on the ground, said in the tooltip; heights through Extrusion; Z placement left to the 3D layer kinds |
| labels and icons | through the engine's existing symbol placement (screen-facing, collision, hidden behind terrain), as the basemap's |
| GeoJSON | a help patch FromGeoJSON -> FeatureLayer; VL.Globe depends on VL.NetTopologySuite.GeoJSON 0.0.4-alpha |

## 3c. Decided, round 3 (the user, 2026-12-23) - the foundation's nodes

Facts: [research/STYLE-PROPS-ANTIMERIDIAN.md](research/STYLE-PROPS-ANTIMERIDIAN.md) (MapLibre/deck.gl/VL.Mapsui properties,
the antimeridian and the poles, what a point style is called).

| node / question | decision | differs from VL.Mapsui |
|---|---|---|
| `MarkerStyle` | Shape (Circle, Square, Triangle, Diamond, Cross, X, Star; Circle), Size (diameter in pixels, 10), Fill Color, Outline Color, Outline Width (0), Rotation (cycles, clockwise); every shape drawn in the shader (SDF), no image. **Done 2026-12-23 (step 4)**: MapLibre's circle layer with the shape and rotation in its metadata ("vl-globe:marker", "vl-globe:rotation"), circle-pitch-scale viewport; StyleByValue between two MarkerStyles sizes and colours points, StyleByCategory colours their fill; help "HowTo Draw points as markers"; MarkerDrawFacts reads each shape's area, the rotation's direction, the outline and the size back from the GPU (two mutations caught). Named as ArcGIS/QGIS/Leaflet do: most libraries call it a marker, point or symbol, and only the circle-only ones say "circle" (the user doubted "CircleStyle") | Mapsui: SymbolStyle, 3 shapes, Scale x 32 px |
| `IconStyle` | Image (SKImage, from vvvv's ImageReader), Size (x the image, 1), Rotation (cycles, clockwise as MapLibre's icon-rotate), Anchor (Center), Offset (px), Allow Overlap (off); faces the screen, collision as the basemap's. **Done 2026-12-25 (step 5)**: MapLibre's symbol layer with icon-image, the picture added to the style's images (GL JS's addImage) and drawn by the engine's symbol path; Size multiplies the picture's pixels, icon-offset divided by it (the spec multiplies it by icon-size); StyleByValue between two IconStyles sizes points by a value; help "HowTo Draw points as icons" with a pin of our own (help/VL.Globe/Assets/pin.png); IconDrawFacts reads size, rotation, anchor, offset, overlap and the top layer's precedence back from the GPU (two mutations caught) | Mapsui: SymbolStyle (Image), no Offset / Allow Overlap |
| `LabelStyle` | Style (under the labels), Attribute, Size (14), Color (black), Halo Color (white .9), Halo Width (2), Offset (px), Allow Overlap (off); CJK through the engine's fonts. A halo by default (MapLibre has none) so labels read on any map; Offset in px, not ems. **Done 2026-12-25 (step 6)**: MapLibre's symbol layers reading each feature's text; glyphs drawn from the machine's fonts by TinySDF's method (LocalGlyphs: nothing fetched, CJK through the system's fallback), measured as the glyph servers' (top = height above the baseline - 26, from MapLibre's fixture); help "HowTo Label features" (Natural Earth's countries named, nothing fetched); LabelDrawFacts reads point, Chinese, anchor and offset, overlap, along a line, inside a polygon and icon-with-label back from the GPU (two mutations caught) | Mapsui: Size 12, Background Color, no Allow Overlap |
| `VectorStyle` | + Line Dash (in line widths), Line Cap (Butt), Line Join (Round; MapLibre's default is Miter). **Done 2026-12-23 (step 3)**: SkiaSharp's SKStrokeCap/SKStrokeJoin as VL.Mapsui; dashes on the GPU as GL JS measures them (at the whole zoom level), up to eight numbers; MapLibre's line-dasharray tests: 13 of 21 pass, round dashes and dots too, and the dashed line-cap and line-join tests (4 in the manifest's ignores: overscaled tiles, a width by zoom and feature; 4 unsupported: a pattern per feature twice, line-offset, zoom history); Liberty's dashed paths, rails and borders drawn dashed | same as Mapsui |
| `StyleByGeometry` | Point, Line, Polygon. **Done 2026-12-25 (step 7)**: each pin's style drawn as its own MapLibre layers, each filtered to its kind of geometry (the fill, line and circle/symbol layers of a basemap), every feature's look from its kind's style; help "HowTo Style by geometry" (one GEOMETRYCOLLECTION, nothing fetched); StyleByGeometryDrawFacts reads 11 cases back from the GPU (two mutations caught: the order, and the filter - a translucent fill drawn by every kind's layers) | same |
| style type (asked 2026-12-23, step 4) | one public type `GlobeStyle`, as VL.Mapsui's `IStyle`: VectorStyle, MarkerStyle and every later style node output it, every Style pin takes it (a widening: 0.2.0-alpha patches keep their links); a MarkerStyle alone styles the points, lines and polygons in VectorStyle's defaults | Mapsui: IStyle; a SymbolStyle alone draws lines and polygons not |
| MarkerStyle's units and rotation (asked 2026-12-23) | **no Units pin**: a marker is sized in screen pixels and faces the screen, as MapLibre's circle (the user, revising the round-3 Pixels/Metres: "如果是marker的话，其实大小不应该依照地面吧，应该是屏幕像素尺寸"); a shape of a size on the ground is a buffered polygon drawn with VectorStyle. Rotation from the screen's up (MapLibre's icon-rotation-alignment viewport) | Mapsui: SymbolStyle in pixels too |
| IconStyle's details (asked 2026-12-25) | Anchor is VL's `RectangleAnchor` (as VL.Skia's DrawImage), Center; Offset in pixels with **y up** (MapLibre's icon-offset is y down); between layers the one drawn on top keeps its symbols (MapLibre places from the top layer down); Allow Overlap = icon-allow-overlap + icon-ignore-placement (shown always, hides nothing); no picture: no point drawn and "IconStyle: no image" in Error Message (MapLibre draws nothing for a missing image); StyleByValue interpolates Size only, the picture Low's; StyleByCategory leaves icons as they are (a picture has its colours); no tint (MapLibre tints SDF icons only) | Mapsui: SymbolStyle's Offset y down |
| LabelStyle's details (asked 2026-12-25) | glyphs from the **machine's own fonts** (the user: "选 B 用本地字体"; GL JS draws CJK so by default, its localIdeographFontFamily), no Font pin yet, regular weight as GL JS's local glyphs for a stack naming no weight; points at the point, lines along the line, polygons at the pole of inaccessibility; an Anchor pin as IconStyle's; with an IconStyle under, icon and text in one symbol layer, shown or hidden together. No Enabled on a style node: switching a layer is its Enabled, as VL.Skia's Rectangle and Text have Enabled and its Fill and Stroke not (the user asked, checked in VL.Skia.vl). Every part of a multi-part polygon labelled, and a polygon over several tiles once per tile's piece, **as MapLibre** (the user: "跟maplibre 一致即可") - Canada named three times at a low zoom | - |
| StyleByGeometry's details (asked 2026-12-25) | an unwired pin: that kind not drawn, "n of m not drawn: StyleByGeometry has no Line style" in Error Message (as VL.Mapsui); a polygon's outline is its Polygon style's line, the Line style for lines only; any style in any pin (MarkerStyle, IconStyle, LabelStyle, StyleByValue, StyleByCategory, Extrusion), and a LabelStyle or StyleByCategory round a StyleByGeometry works on every kind; StyleByValue between two StyleByGeometry is said, not drawn as meant (two sets of styles cannot be blended); polygons under lines under points; Multi* is its kind, a GeometryCollection is drawn part by part, each in its kind's style (as geojson-vt splits one); Geometry draws it too, as it reads no attribute | Mapsui: the same pins and the same unwired rule |
| antimeridian | longitudes past +-180 (MapLibre's own example) and RFC-cut parts both drawn right, no outline along the cut; a jump over 180 degrees is NOT turned into the short way (it would break rings closed along +-180 such as Natural Earth's Antarctica) - an option later if wanted | - |
| poles | vectors stop at +-85.05 degrees as now; parts beyond are reported in Error Message; filling to the pole later (MapLibre's globe has the same open issue, #6072) | - |
| order of work | 1 correctness (a test per geometry kind, the empty-point crash, SRID, errors reported, antimeridian), 2 GeoJSON help, 3 VectorStyle line pins, 4 MarkerStyle, 5 IconStyle, 6 LabelStyle, 7 StyleByGeometry; each seen in vvvv; any decision the design does not cover is asked first | - |

## 4. The open design question under everything: how data enters a layer

- **deck.gl:** `data` plus accessors.
- **kepler.gl:** a table plus "colour by field X".
- **VL.Globe today:** a FeatureLayer of NTS features, with a style node (`StyleByValue`) naming an attribute.
- **vvvv's own idiom:** spreads, one per channel (Stride's instancing takes a Spread of transforms).

Which one, or which mix, decides every layer node of steps 1-3, so it is asked first.

## 5. Phase 2, decided (the user, 2026-12-25)

The surveys: [research/DECKGL-GAP.md](research/DECKGL-GAP.md) and [research/STRIDE-CONTENT.md](research/STRIDE-CONTENT.md).
What they found, in short: of the fifteen basics of a globe visualisation, seven are in place (basemap, points and lines
by value, picking, labels and icons, extrusion, terrain) and choropleth classification is partial; missing are
highlight, a legend, arcs, heatmap, aggregation into columns, filter and time, 3D Tiles. The larger gap is how data
enters: FeatureLayer tiles its features (geojson-vt), so any change re-tiles everything, while deck.gl's fast path is an
array per channel - a vvvv spread. And deck.gl's GlobeView has "No high-precision rendering at high zoom levels (> 12)",
no heatmap, contours or masks: street level on a globe is still VL.Globe's own.

| question | decision |
|---|---|
| Stride content | VL.Globe owns only **where on the earth, in numbers the GPU holds**; Stride, vvvv and VL.Fuse draw (instancing, ShaderFX, particles, models). First an anchor and `ToLocal`/`FromLocal` with two help patches; a model layer in Input (on Stride's instancing) when a dataset needs it; a ShaderFX `GeoToView` last or never. As Cesium for Unreal and ArcGIS for Unity: an anchor and local metres |
| how data enters | **two paths**: NTS features into FeatureLayer for GIS data that changes rarely; a spread per channel (positions, colours, sizes ...) for the new instanced layers, uploaded as instance buffers, not tiled, with a helper that splits features into channels. deck.gl's own split (primitive layers on attributes, composite layers on objects). Pick on the instanced path returns an index |
| height | FeatureLayer keeps Z dropped (3b); the instanced path takes metres with a Height Reference (Sea Level / Ground), as GlobePositionComponent and CesiumJS |
| time and animation | no built-in per-feature transition (vvvv's Damper and interpolation on a spread do it); a time channel in relative seconds with `Current Time` and `Filter Range` for filtering, playback, trails and fades |
| order | 1 highlight (an overlay drawing the picked feature again) and `Classify` (quantile, jenks, sqrt, log; breaks as an output for StyleByValue and a legend); 2 the Stride bridge; 3 the instanced path with height (points in metres, columns, arcs); 4 time and trips; 5 aggregation (hexagon/H3 on the CPU), then the heatmap; 6 the model layer; 7 3D Tiles researched, then placed (here or a package of its own) |
| documents | both surveys committed; this section; ROADMAP "Data visualisation, phase 2" |

## 5a. Phase 2 step 1 - highlight and classification (asked and built 2026-12-25)

The survey: [research/HIGHLIGHT-CLASSIFY.md](research/HIGHLIGHT-CLASSIFY.md) (deck.gl, MapLibre, ArcGIS, CesiumJS, kepler.gl,
QGIS; Ckmeans; legends and ramps; what vvvv has).

| question | decision |
|---|---|
| highlight: a node? | **no node, a help patch** (the user asked whether vvvv's packs do it so: none of them has a highlight node - VL.Skia's `Example Hovering` and VL.Stride's `HowTo Intersect Mouse with a Primitive` hit-test, `Switch (Boolean)` a colour and draw with it; the node-design rule "three existing nodes wired = a help patch"). `HowTo Highlight the picked feature`: Pick's Features into a second FeatureLayer over the data (kepler.gl's hover layer), a click = `TogEdge` of the Mouse's Left Pressed sampling them with `S+H`. Pick looks only in its own Input, so the highlights never pick themselves (VL.Mapsui dropped its highlight over that). No loop: the view from GlobeCamera and the cursor from the Mouse node, both before the window. A node, or deck.gl's highlight on the GPU, only if a hover lags (FeatureLayer re-tiles on a change) or a vector tile feature shows only its tile's piece - measured first |
| highlight's look | kepler.gl's: a yellow #FCF21A outline, 2 px, no fill, for the hover; the click a translucent yellow fill and a 3 px outline; any style may be wired instead |
| breaks into StyleByValue | a `Breaks` pin, last: each class one of Colors (one per class; other counts blended evenly; none: YlOrRd in ColorBrewer's own colours for that many classes), MapLibre's `step`; Min and Max not used then; unconnected = as before |
| `Classify`, `Classify (Features)` [Globe.Styles] | Values (or Features + Attribute, read as StyleByValue reads it), Method, Classes (5) -> Breaks (classes + 1), Counts, Labels ("a – b"), Success, Error Message. Process nodes: computed once per content. A value v is in class i when Breaks[i] <= v < Breaks[i+1], the largest in the last |
| methods | Quantile (default; R type 7 as QGIS, d3, numpy), NaturalBreaks (Ckmeans, exact, ported from simple-statistics), EqualInterval, Logarithmic; no standard deviation yet. NaN left out and counted; Logarithmic leaves out values not above 0 and counts them; NaturalBreaks makes fewer classes when there are fewer different values; Quantile merges inner breaks that repeat (classes that would hold nothing); Equal Interval keeps empty classes, as QGIS |
| `Scale` on StyleByValue | Linear (default), Sqrt (a point's area by the value: d3's scaleSqrt, kepler.gl's radius), Log (Min and Max above 0, else said and drawn straight; values not above 0 not drawn and counted) - sqrt is a size scale, not a classification (the survey's correction of round 5) |
| `Palette` [Globe.Styles] | Scheme (ColorBrewer's 27 sequential and diverging schemes, viridis, magma, inferno, plasma; YlOrRd first), Count (5), Reverse -> Colors. ColorBrewer's own colours for 3-9 classes (11 diverging), blended from its largest set outside; the viridis family sampled as d3's ramp. Values from d3-scale-chromatic 3.1.0 by a script (THIRD-PARTY-NOTICES) |
| legend | no node: Labels, Counts and Palette's Colors side by side in `HowTo Classify values` |

**Built 2026-12-25.** Tests: `ClassifyFacts` (24: numpy's quantiles, natural breaks against an exhaustive search of every
split, edge cases, identity, Breaks and Scale, Palette's colours against colorbrewer2.org), and
`StyleByValueDrawFacts.EachClassIsDrawnInItsOwnColour` reads three classes' colours back from the GPU; two mutations
caught (a Ckmeans back-pointer, the class of a value on a break). Seen in vvvv: `HowTo Classify values` (countries by
population, 36/35/35/35/36 in five quantile classes) and `HowTo Highlight the picked feature` (a scratch copy with the
cursor fixed and the click held drew Libya outlined and filled), 0 errors in both logs.

**The user's hover by hand, 2026-12-25: it "hovered twice", a flash** - two causes, both fixed the same day and seen
again by the user ("似乎ok"): Pick hit polygons within its tolerance, so near a border both countries came back and the
highlight changed A, A+B, B (now a polygon only by containment, as MapLibre's fill layer and VectorPicker's "fill");
and every change of a FeatureLayer's content made a new GPU service whose tiles took frames to build, blank meanwhile
(now the old one is drawn until the new one's tiles are all built, GpuLayer.Previous, as VectorTiles keeps its old style).
Tests `PickFacts.BesideABorderOnlyThePolygonUnderThePointIsHit`, `ShapeChangeFacts`, each failing with its fix undone.
No node needed. **Also decided:** what a shape layer draws but may look wrong (invalid, past 85.05 degrees) goes to
vvvv's log once per content, no longer the node's warning (Success stays true) - it read as an error on every patch of
Natural Earth's countries; what is not drawn at all stays on the node (revises Q9's "counted" in the table above).
