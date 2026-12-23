# GIS features, round 1: measurement, great-circle lines, style by value

Written 2026-12-23, before any code, at the user's word: "可以都做。做的时候都请做好充分的准备工作，参考社区的开发方式，
还有我们的结点设计skills". The three items are ROADMAP's "After" list (Measurement, Great-circle arcs,
`StyleByValue`), chosen after 0.2.0-alpha by the user's direction "GIS features before visual polish".

Section 1 is what the family already has; section 2 the survey of other libraries (every line read from source or
docs, cited); sections 3-5 one proposal per feature, with the decisions that are the user's in **bold**; section 6
the order of work.

## 1. What the family has today

| thing | where | what it does | gap |
|---|---|---|---|
| `Length`, `Area`, `Distance` | VL.NetTopologySuite (`GeometryNodes.Inspection.cs`, `OperationNodes.cs`) | NTS's planar `Geometry.Length` / `Area` / `Distance` | on longitude/latitude they answer in **degrees** and square degrees - no node in the family gives metres on the earth |
| `Densify` | VL.NetTopologySuite (`OperationNodes.Refine.cs`) | planar `Densifier`, Spacing in the geometry's units | planar: on lon/lat it adds points along the straight lon/lat line, not the great circle |
| PROJ's geodesic | SharpProj, under VL.PROJ | `GeoDistance`, `GeoArea`, NTS extensions `MeterDistance`, `MeterArea` (Karney, any CRS) | no node; VL.PROJ is a native package (PROJ + SQLite, 4.7 MB) neither map package depends on |
| how VL.Globe draws a line | `Engine/Styling/GeometryStyle.cs` -> inline GeoJSON -> vector tiles cut in Web Mercator (as geojson-vt) | each segment is straight **in Mercator** - a rhumb line, as MapLibre on its globe | London-New York is drawn as a rhumb line: 5,794 km against the great circle's 5,570 km (4.0 % longer, on a 6,371 km sphere), and south of a flight path |
| per-feature colour, opacity, width, extrusion height | the GPU vector path (`VectorBucket`: `ColorPerFeature`, `OpacityPerFeature`, `WidthPerFeature`, fill-extrusion height) | data-driven MapLibre paint (`match`, `interpolate`, `step`, `get`) is already drawn for vector tiles | `FeatureLayer` writes its features with **empty properties** (`"properties":{}`) and one `VectorStyle` - nothing per feature |
| `StyleByValue`, `StyleByGeometry` | VL.Mapsui (`StyleByValueNode.cs`): Attribute, Min, Max, Min Style, Max Style, Colors | a numeric attribute's range onto the range between two styles; Colors = a ramp evenly spaced over Min..Max; a feature without the attribute is not drawn and counted in FeatureLayer's Error Message | VL.Globe has neither; the two packages share FeatureLayer / VectorStyle by design ("a patch moves between the 2D map and the globe by changing the category") |
| colour ramps in vvvv's packs | VL.CoreLib 2026.8.0 | `Lerp`, `LerpHSLA`, `Map (Range)`, `MapClamp`; no gradient or ramp type | a ramp is a `Spread<RGBA>`, as VL.Mapsui's Colors |

## 2. The survey (2026-12-23)

### 2.1 Measurement

| library | API | maths | default unit | holes |
|---|---|---|---|---|
| Turf.js | `distance`, `length`, `area` | sphere, `earthRadius = 6371008.8` (helpers/index.ts), haversine; area by Chamberlain & Duquette (JPL 07-03) | km (`units` option); area m² | subtracted |
| OpenLayers | `ol/sphere` `getDistance`, `getLength`, `getArea` | sphere, `DEFAULT_RADIUS = 6371008.8` "mean Earth radius (1/3 * (2a + b)) for the WGS84 ellipsoid" | m, m² | subtracted |
| Google Maps JS | `geometry.spherical.computeDistanceBetween`, `computeLength`, `computeArea` | sphere | m, m² | - |
| ArcGIS JS | `geodeticLengthOperator`, `geodeticAreaOperator`, `geodeticDensifyOperator` | WGS84 ellipsoid; `curveType` geodesic (default) / loxodrome / great-elliptic / ... | `unit` option, metres | - |
| QGIS | Measure Line / Area tools | "the default measurement metric is ellipsoidal" (the project's ellipsoid) | project setting | - |
| CesiumJS | `EllipsoidGeodesic.surfaceDistance` | WGS84, Vincenty | m | - |
| PROJ `geod`, GeographicLib | `geod -I`, `Geodesic.WGS84` | Karney 2013 - the reference | m | - |
| MapLibre GL JS | none built in | - | - | - |

- Two camps: web map libraries use a sphere of 6,371,008.8 m (Turf, OpenLayers, Google); GIS tools use the WGS84
  ellipsoid (ArcGIS, QGIS, Cesium, PROJ). Karney on WGS84 is what QGIS and ArcGIS agree with; the sphere is up to
  ~0.5 % off.
- Functions return metres / m²; a unit is an option, never a separate function.
- **Measuring with the mouse is never the maths function**: a widget (ArcGIS, QGIS) or an example composing a draw
  interaction with the functions (OpenLayers' measure example, a tooltip at the last point).

### 2.2 Great-circle lines

| library | API | default for a long segment | sampling |
|---|---|---|---|
| Turf | `greatCircle(start, end, {npoints, offset})` | - (an operation) | `npoints = 100`; across the antimeridian a MultiLineString |
| CesiumJS | `PolylineGraphics.arcType` NONE / GEODESIC / RHUMB | **GEODESIC** | `granularity` 1° |
| deck.gl | `ArcLayer` `greatCircle`, `getHeight`, `getTilt`, `numSegments` | `greatCircle: false` (a raised arc) | 50 segments; `GreatCircleLayer` removed in 8.2: "use ArcLayer with greatCircle: true, getHeight: 0" |
| ArcGIS | `geodeticDensifyOperator(geom, maxSegmentLength, {curveType})` | - (an operation) | by length |
| Google Maps | `PolylineOptions.geodesic` | `false` | - |
| MapLibre (globe) | none | straight in Mercator (subdivided in tile space; developer-guides/globe.md) | - |
| PROJ `geod` | `+n_S` / `+del_S` | - | by count or spacing |

- Globe-native libraries follow the great circle by default (Cesium); map-native ones draw straight lines and offer the
  great circle as an option or an operation (Google, deck.gl, MapLibre, ArcGIS, Turf).
- Everybody samples: a great circle is a line densified along the geodesic, by count or by spacing.
- Raised arcs (flight paths) are deck.gl's `ArcLayer`: a height per feature and a tilt.

### 2.3 Style by attribute value

| library | categorical | classed | continuous | other |
|---|---|---|---|---|
| MapLibre | `match` (last argument the fallback) | `step` | `interpolate` (linear, exponential; -hcl, -lab) | `case` |
| deck.gl | accessors; carto `colorCategories` (`othersColor`) | `colorBins` | `colorContinuous` | `nullColor` |
| ArcGIS | `UniqueValueRenderer` (`defaultSymbol`) | `ClassBreaksRenderer` + classification: equal-interval, quantile, natural-breaks, standard-deviation, manual | visual variables (color, size, opacity) | - |
| QGIS | Categorized | Graduated: equal interval, quantile, Jenks, pretty, std dev, logarithmic | colour or size method | Rule-based |
| Cesium 3D Tiles | `conditions` | `conditions` | - | expressions |
| OpenLayers | style function `(feature, resolution) => Style` | same | same | - |
| VL.Mapsui | - | - | `StyleByValue` (Min/Max, two styles, Colors) | `StyleByGeometry` (by type) |

- Four kinds everywhere: categorical (with a fallback), classed, continuous ramp, size by value.
- Classification methods (quantile, Jenks) belong to ArcGIS and QGIS; MapLibre and deck.gl take the breaks from
  the user.

## 3. Measurement

### Proposal

Three static operations, in metres on the WGS84 ellipsoid (Karney), on NTS geometries in longitude/latitude:

| node | in | out | as |
|---|---|---|---|
| `Distance (Geodesic)` | `A`, `B` : Coordinate | `Result` : metres | Turf `distance`, OpenLayers `getDistance`, PROJ `geod -I` |
| `Length (Geodesic)` | `Geometry` | `Result` : metres (every line of it; a polygon's rings) | Turf `length`, ArcGIS `geodeticLength` |
| `Area (Geodesic)` | `Geometry` | `Result` : m², holes subtracted | Turf `area`, ArcGIS `geodeticArea` |

- Variants in parentheses beside NTS's planar `Length`, `Area`, `Distance`, so the NodeBrowser shows both and the
  tooltip says which to use on lon/lat (skill section 3: variants in parentheses).
- **Ellipsoid (Karney, GeographicLib.NET: MIT, managed, no dependencies, net8, 1.6 M downloads) or sphere
  (6,371,008.8 m, ~0.5 % off, no dependency)?** Recommended: the ellipsoid - the user's standard is street level,
  and QGIS, which a GIS user checks against, measures on it.
- **Where do they live?** VL.NetTopologySuite (the centre: VL.Mapsui and VL.Globe users both get them, the type is
  NTS's), VL.PROJ (SharpProj already has Karney; but a native package neither map depends on), or VL.Globe alone.
  Recommended: VL.NetTopologySuite.
- Measuring with the mouse is a **help patch**, not a node (skill section 1: reached by wiring existing nodes; the
  community's own split, 2.1): GlobeWindow's Cursor -> `ScreenToGlobe` on a click -> a spread of Coordinates ->
  `Length (Geodesic)` / `Area (Geodesic)` and a `Geometry` layer drawing the line. The result in an IOBox; a label
  on the globe needs text for shape layers, which VL.Globe does not have yet (a `LabelStyle`, VL.Mapsui has one) -
  a later item, not this round.

## 4. Great-circle lines

### Proposal

- An operation, not a layer switch: **`Densify (Geodesic)`** - a geometry's every segment replaced by points along
  the great circle (the ellipsoid's geodesic), one at most every `Spacing` metres. Beside NTS's planar `Densify`, in
  the same package as section 3. Works for VL.Mapsui too (a great circle on a 2D map is the curve it should be).
  As ArcGIS's `geodeticDensifyOperator`, PROJ's `+del_S`, Turf's `greatCircle` by spacing.
- Across the antimeridian on a flat map the line would cross the whole map (Turf splits it into a MultiLineString);
  on the globe it must not split. **Split or not**: recommended not split (the globe draws it right; a later
  VL.Mapsui help can split).
- VL.Globe keeps drawing segments straight in Mercator (MapLibre's behaviour; Cesium differs). No new pin on
  FeatureLayer: whoever wants a great circle densifies, which the help shows on London-New York with both lines.
- Raised 3D arcs (deck.gl `ArcLayer`) are a layer of their own, height and tilt per feature - **later, if asked**.

## 5. Style by value

### Proposal

`StyleByValue [Globe.Styles]`, shaped as VL.Mapsui's (same pins, same order, same rule for missing values), so a
patch moves between the two packages:

| pin | meaning |
|---|---|
| `Attribute` | the numeric attribute to read |
| `Min`, `Max` | the values drawn with Min Style and Max Style; outside clamped |
| `Min Style`, `Max Style` | two `VectorStyle`s; fill, line colour and line width interpolate |
| `Colors` | two or more fill colours evenly spaced from Min to Max, replacing the blend |

- Built on what the GPU already draws: FeatureLayer writes each feature's attributes into its GeoJSON properties,
  and the style becomes MapLibre `interpolate` expressions on `["get", attribute]` - no new draw path (the rule
  "one architecture over special cases").
- A feature whose attribute is missing or not a number is not drawn, and FeatureLayer's Error Message counts it,
  as VL.Mapsui.
- `FeatureLayer`'s `Style` pin then takes either a `VectorStyle` or a `StyleByValue` - one style type in VL.Globe
  (today `GlobeVectorStyle`, a record) must become a base both nodes produce. Link-keeping: the pin keeps its name;
  its type widens.
- **Also categorical (`StyleByCategory`: values -> colours with a fallback, MapLibre `match`, QGIS Categorized)?**
  VL.Mapsui has none; adding it to VL.Globe alone would make the packages drift. Recommended: VL.Globe now, VL.Mapsui
  gets the same node in its next round.
- **Height by value (a 3D choropleth, fill-extrusion `["get", ...]`)?** The GPU has it (buildings); a `Height`
  attribute on the style. Recommended: later, its own item.
- Classification (quantile, Jenks) is not a pin: Min/Max and evenly spaced Colors are MapLibre's level; a patch that
  wants quantiles computes the breaks (a help can show it).

## 6. Decided by the user, 2026-12-23

| question | answer |
|---|---|
| ellipsoid or sphere | the WGS84 ellipsoid, Karney (GeographicLib.NET) |
| where measurement and `Densify (Geodesic)` live | first VL.NetTopologySuite; **changed the same day to VL.PROJ** - the user asked why NTS, which has no ellipsoid maths: the node would wrap no NTS function, and in other ecosystems geodesy sits with the CRS library (pyproj's `Geod.geometry_length` / `geometry_area_perimeter`, "the geodesic length (meters) of the shapely geometry", since pyproj 2.3.0, pyproj4.github.io/pyproj/stable/api/geod.html; GeoTools' `GeodeticCalculator`, "Performs geodetic calculations on an ellipsoid", in package `org.geotools.referencing`). SharpProj 9.5001.295 exposes only `GeoDistance`/`GeoArea` (no line or position along it), so VL.PROJ takes GeographicLib.NET (MIT, managed) for all four: the same Karney algorithm PROJ's src/geodesic.c carries (its header: "a C implementation of the geodesic algorithms described in C. F. F. Karney, Algorithms for geodesics, J. Geodesy 87, 43--55 (2013)"). The first build stays on VL.NetTopologySuite's `feature/geodesic` branch, unmerged |
| great circles | an operation node, `Densify (Geodesic)`; FeatureLayer unchanged. **At the antimeridian a line is cut into a MultiLineString** (the user, the same day): section 4's "the globe draws it right" was wrong - `MapStyleDocument.Pos` maps longitude linearly into Mercator and `TileClip` does not wrap, so a step from 179.9 to -179.9 drew the long way round; RFC 7946 section 3.1.9 and Turf's greatCircle cut there. Polygons are not cut |
| style by value, this round | `StyleByValue`, plus `StyleByCategory` and height by value (`Extrusion`) |

## 7. Style by value as built (2026-12-23)

One style type stays: `GlobeVectorStyle`, with two internal, optional functions of a feature (a look, a height). The
three nodes are process nodes handing out the same object while their inputs hold, compared by content (a static
`VectorStyle` makes an equal record every frame). FeatureLayer computes each feature's look on the CPU and writes it
into the feature's GeoJSON properties (`f`, `l`, `w`, `r`, `h`); the style GeometryStyle writes reads them with
`["get", ...]` - the GPU path every vector layer takes, nothing new in the shaders. Polygons with a height are a
`fill-extrusion` layer, lit and shadowed as buildings.

| node | inputs | output | unconnected |
|---|---|---|---|
| `StyleByValue [Globe.Styles]` | Attribute, Min, Max, Min Style, Max Style, Colors | Result | ColorBrewer YlOrRd, outline in the fill's colour |
| `StyleByCategory [Globe.Styles]` | Attribute, Values, Colors, Style | Result | Tableau 10 per value; others in Style's fill |
| `Extrusion [Globe.Styles]` | Input, Attribute, Scale | Output (fluent: style in, style out) | default style; Scale 1 = metres |

The review (vvvv-node-design section 1a):
- What each changes besides its output: nothing. FeatureLayer, which reads it, leaves features without a number
  undrawn and counts them in its Error Message (VL.Mapsui's rule); `Geometry` with such a style says it has no attributes.
- Pins: StyleByValue's are VL.Mapsui's, in its order; StyleByCategory's values and colours pair as ForEach (the shorter
  decides); no Enabled (a style is a value, as VectorStyle). Link-keeping: all new, FeatureLayer's Style pin unchanged.
- One difference from VL.Mapsui, a default: with no style wired Mapsui's StyleByValue draws nothing, ours a ramp.
- VL.Mapsui gets `StyleByCategory` (and `Extrusion` has no 2D meaning there) in its next round.

Tests: `StyleByValueFacts` (15: ramps, blends, missing values, opacity, identity, categories, extrusion, the JSON and
its buckets), `StyleByValueDrawFacts` (2, read back from the GPU: two colours and nothing for the third; a tall
square covers more than a flat one) - both negative-tested. Help: `Layers\HowTo Style by a value` (VL.Mapsui's
patch, its layout kept, the nodes swapped), `HowTo Style by a category`, `HowTo Raise features by a value`, each
opened in vvvv (0 errors).

## 8. Order of work, once decided

1. Section 5 first: it touches only VL.Globe and a path that exists (properties into GeoJSON, expressions out).
2. Section 3 and 4 together: one dependency, one file of geodesic maths, in the package decided above; tests against
   GeographicLib's published test set (GeodTest) and against Turf/OpenLayers' sphere to show the difference.
3. Help patches: `Styles\HowTo Colour features by a value`, `HowTo Measure on the globe`, `HowTo Draw great-circle
   lines`; each run in vvvv (Shoot-Patch) before hand-over.
4. Each node reviewed against the skill (pins table, section 1a's questions) in this document before it is called done.
