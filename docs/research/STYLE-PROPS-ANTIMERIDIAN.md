# Style properties (MapLibre, deck.gl) and antimeridian / pole handling — research for VL.Globe

Fetched 2026-12-23. Primary sources were downloaded and read locally (copies in `research\dl\` next to this file):

- MapLibre Style Spec machine-readable reference (the source of https://maplibre.org/maplibre-style-spec/layers/):
  https://raw.githubusercontent.com/maplibre/maplibre-style-spec/main/src/reference/v8.json
- deck.gl docs: https://raw.githubusercontent.com/visgl/deck.gl/master/docs/api-reference/layers/{scatterplot,icon,text,polygon,geojson,path}-layer.md
  and core/layer.md (wrapLongitude); icon shader `modules/layers/src/icon-layer/icon-layer-vertex.glsl.ts`
- geojson-vt (mapbox, v5.0.4): https://github.com/mapbox/geojson-vt src/wrap.js, convert.js, clip.js, index.js
- **@maplibre/geojson-vt v7.1.1** (the fork MapLibre GL JS 6.23.1 actually depends on — `"@maplibre/geojson-vt": "^7.1.1"` in
  https://raw.githubusercontent.com/maplibre/maplibre-gl-js/main/package.json): https://github.com/maplibre/geojson-vt src/wrap.ts, convert.ts,
  world-coordinate-helper.ts, definitions.ts
- RFC 7946: https://www.rfc-editor.org/rfc/rfc7946.txt
- Natural Earth ne_110m_admin_0_countries.geojson: https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/ne_110m_admin_0_countries.geojson (parsed)
- MapLibre GL JS issues/PRs via the GitHub API (#6072, #6248, #7528, #7578, #7896, #9354, #5380)
- antimeridian (Python) algorithm doc: https://raw.githubusercontent.com/gadomski/antimeridian/main/docs/the-algorithm.md
  (its readthedocs page redirected to a 404 — read from GitHub instead)

---

## Part 1 — style properties

"DD" = data-driven (`property-type` in v8.json: `data-driven` / `cross-faded-data-driven` / `color-ramp`); "const" = `data-constant`.

### MapLibre circle layer

| property | default | unit / values | DD | quoted doc |
|---|---|---|---|---|
| circle-radius | 5 | pixels, min 0 | DD | "Circle radius." |
| circle-color | `#000000` | color | DD | |
| circle-stroke-width | 0 | pixels | DD | "Strokes are placed outside of the circle-radius." |
| circle-stroke-color | `#000000` | color | DD | |
| circle-opacity | 1 | 0..1 | DD | |
| circle-blur | 0 | (unitless) | DD | "1 blurs the circle such that only the centerpoint is full opacity." |
| circle-pitch-alignment | `viewport` | map / viewport | const | map: "aligned to the plane of the map"; viewport: "aligned to the plane of the viewport" |
| circle-pitch-scale | `map` | map / viewport | const | map: "scaled according to their apparent distance to the camera"; viewport: "not scaled" |
| circle-translate | [0,0] | pixels; "negatives indicate left and up" | const | |

### MapLibre symbol layer

| property | default | unit / values | DD | note |
|---|---|---|---|---|
| icon-image | none | sprite image name (resolvedImage) | DD | |
| icon-size | 1 | "factor of the original icon size"; "1 is the original size" | DD | |
| icon-rotate | 0 | degrees, "Rotates the icon **clockwise**." | DD | |
| icon-anchor | `center` | center,left,right,top,bottom,top-left,… | DD | "Part of the icon placed closest to the anchor." |
| icon-offset | [0,0] | "Positive values indicate right and down"; "Each component is multiplied by the value of icon-size to obtain the final offset in pixels" | DD | |
| icon-allow-overlap | false | bool | const | |
| icon-pitch-alignment | `auto` | map / viewport / auto (= icon-rotation-alignment) | const | |
| text-field | `''` | formatted | DD | |
| text-font | ["Open Sans Regular","Arial Unicode MS Regular"] | font stack | DD | |
| text-size | **16** | pixels | DD | |
| text-color | `#000000` | | DD | |
| text-halo-color | `rgba(0,0,0,0)` (transparent) | | DD | |
| text-halo-width | **0** | pixels; "Max text halo width is 1/4 of the font-size." | DD | |
| text-halo-blur | 0 | pixels, "fadeout distance towards the outside" | DD | |
| text-anchor | `center` | same 9 values | DD | |
| text-offset | [0,0] | **ems**; "Positive values indicate right and down" | DD | |
| text-radial-offset | 0 | ems | DD | |
| text-variable-anchor | none | array of anchors, tried in order | const | requires symbol-placement point |
| text-allow-overlap | false | | const | |
| text-rotate | 0 | degrees, clockwise | DD | |
| symbol-placement | `point` | point / line / line-center ("line … Can only be used on LineString and Polygon") | const | |
| symbol-sort-key | none | number; "lower sort keys are drawn and placed first"; with overlap false, lower = priority | DD | |

### MapLibre line layer

| property | default | unit / values | DD | note |
|---|---|---|---|---|
| line-width | 1 | pixels | DD | |
| line-dasharray | none | **line widths**: "To convert a dash length to pixels, multiply the length by the current line width." | cross-faded-DD (but doc: "arrays cannot be read from or derived from feature properties") | |
| line-cap | `butt` | butt/round/square | DD | |
| line-join | **`miter`** | bevel/round/miter | DD | |
| line-offset | 0 | pixels; positive = right of direction; on polygons positive = inset | DD | |
| line-gap-width | 0 | pixels; "Draws a line casing outside of a line's actual path" | DD | |
| line-gradient | none | color-ramp; requires GeoJSON source with `lineMetrics: true` | color-ramp | |

### MapLibre fill layer

| property | default | DD | note |
|---|---|---|---|
| fill-color | `#000000` | DD | |
| fill-pattern | none | cross-faded-DD | sprite name; "image width and height must be a factor of two" |
| fill-outline-color | none = matches fill-color | DD | requires `fill-antialias: true` and no fill-pattern (it is the 1-px antialiasing stroke, not a width-able line) |
| fill-antialias | true | const | |

### deck.gl

| layer | prop | default | note |
|---|---|---|---|
| ScatterplotLayer | radiusUnits | **'meters'** | meters / common / pixels |
| | getRadius | 1 | "in units specified by radiusUnits" |
| | radiusScale | 1 | |
| | radiusMinPixels / radiusMaxPixels | 0 / MAX_SAFE_INTEGER | clamp in pixels |
| | stroked / filled | false / true | |
| | lineWidthUnits | 'meters' | getLineWidth default 1 |
| | getFillColor / getLineColor | [0,0,0,255] | 0–255 RGBA |
| | billboard | **false** | "If false circles face up (i.e. are parallel with the ground plane)" |
| IconLayer | sizeUnits | 'pixels' | getSize 1, "By default the size controls the height of the object" (sizeBasis) |
| | billboard | **true** | |
| | getAngle | 0 | "in degrees" — direction not stated in docs; from the shader (`rotate_by_angle` before `pixelOffset.y *= -1`) a positive angle turns right→up, i.e. **counter-clockwise on screen** (derived, not documented) |
| | getPixelOffset | [0,0] | "Screen space offset … in pixel unit" |
| TextLayer | getSize | **32** | sizeUnits 'pixels' |
| | billboard | true | |
| | background | false | getBackgroundColor [255,255,255,255], backgroundPadding px, getBorderColor/Width |
| | outlineWidth | 0 | "relative to the font size. Only effective if fontSettings.sdf is true" |
| | outlineColor | [0,0,0,255] | |
| | getTextAnchor | 'middle' | start / middle / end; getAlignmentBaseline 'center' (top/center/bottom) |
| | characterSet | ASCII 32–128 | 'auto' detects the data's characters (cost) — relevant to CJK |
| | fontFamily | 'Monaco, monospace' | |

### Differences that matter for VL.Mapsui → VL.Globe

- **Units**: MapLibre = pixels everywhere except text-offset/radial-offset (ems), icon-offset (× icon-size), dash (line widths).
  deck.gl defaults circles and line widths to **metres** (with pixel clamps), icons/text to pixels. VL.Mapsui: Scale 1 = 32 px
  (neither); LabelStyle Offset in px (MapLibre: ems).
- **Angles**: MapLibre degrees clockwise; deck.gl degrees, counter-clockwise (derived). VL.Mapsui: cycles (family rule).
- **Defaults**: line-join miter (Mapsui Round); line-width 1 (Mapsui 2); text-size 16 (Mapsui 12; deck 32); halo transparent/0
  (Mapsui white .9 / 2); circle-radius 5 px (Mapsui 32 px × Scale/2?); circle stroke 0; dash in line widths (same as Mapsui).
- **Pitch/billboard** is the one new concept on a globe: MapLibre circles default to viewport-aligned and distance-scaled;
  deck Scatterplot defaults to ground-flat, Icon/Text to billboard.

---

## Part 2 — antimeridian and poles

### RFC 7946

§3.1.9: "Any geometry that crosses the antimeridian SHOULD be represented by cutting it in two such that neither part's
representation crosses the antimeridian." Examples: a 170°E→170°W line as a MultiLineString `[[170,45],[180,45]],[[-180,45],[-170,45]]`;
a rectangle as a MultiPolygon of two parts sharing ±180 edges. §5.3 (bbox only): a cap over the North Pole is
`[-180, minlat, 180, 90]`; "Implementers MUST NOT use latitude values greater than 90 or less than -90 to imply an extent that is not
a spherical cap." Nothing in RFC 7946 says how a polygon *containing* a pole is written; the convention is below.

### geojson-vt (both the mapbox original and MapLibre's fork)

- **Projection is linear in longitude**: `projectX(lng) = lng/360 + 0.5` (maplibre `world-coordinate-helper.ts`; same in mapbox
  `convert.js`). There is **no detection of a ±180 jump** in convert (grep for 180/antimeridian finds only projectY/comments). So a
  ring 170 → -170 is taken literally: it spans 340° the long way round (derived from code).
- **Coordinates beyond ±180 are supported and are the intended way**: `wrap()` clips the features to the left world copy
  `[-1-buffer, buffer]`, centre `[-buffer, 1+buffer]`, right `[1-buffer, 2+buffer]`, shifts left/right parts by ±1 world, and merges:
  a polygon from 170 to 190 ends up as its 170–180 part plus its 180–190 part shifted to -180..-170, each with a tile-buffer overlap.
  mapbox comment in convert.js: "lng beyond ±360 (e.g. lines crossing the antimeridian into the next world copy)".
- MapLibre fork option `wrap` (default true): "Whether the world wraps around the antimeridian. With `true`, features near the left
  or right edge are copied across it…". `buffer` default 64 in geojson-vt; MapLibre's GeoJSONSource passes 128 (`options.buffer !== undefined ? options.buffer : 128`, geojson_source.ts).
- **Latitude is clamped** to the Mercator square: `y < 0 ? 0 : y > 1 ? 1 : y` — anything poleward of ~85.05° collapses onto the edge.

### MapLibre GL JS

- Official example "Display line that crosses 180th meridian"
  (https://maplibre.org/maplibre-gl-js/docs/examples/display-line-that-crosses-180th-meridian/): "if the longitude of the second point
  minus the longitude of original (or previous) point is >= 180, subtract 360 … If it is less than 180, add 360" — i.e. MapLibre's
  advice is *unwrapped* longitudes beyond ±180, not RFC cutting.
- Globe: #6248 "GeoJSON layers partially rendered twice with globe projection" — the ±360 buffer copies wrapped round the sphere
  at z0. A data-level fix (#7528: split instead of wrap, `worldCopies:false`) was abandoned; fixed by #7896 (merged 2026-07-29):
  "Tile sources duplicate geometry near the antimeridian into the tile buffer, shifted by +/-360 degrees. This is standard
  behavior, geojson-vt does it in wrap(), and tippecanoe does the same … the zoom 0 tile is clipped to its extent in the fragment shader".
- Poles on the globe are **still broken upstream**: #6072 (open) "Issues rendering GeoJSON at the poles … a circle will be 'cut out'
  of the polygon at the pole"; #7578 "Clipping on poles"; open PR #9354 (2026-12-14) "preserve polar latitudes in opt-in globe GeoJSON
  fill and line layers": "A polygon covers the South Pole except for an inlet … The inlet renders all the way to the pole and the line
  layer draws a circle at the Mercator limit. A polygon entirely between 86°S and 89°S can disappear" and "The thin meridian is an
  explicit cut edge in the supplied ring. The line layer still strokes it."

### How a pole polygon is written — Natural Earth Antarctica (parsed, ne_110m)

One ring of 556 points, lon -180..180, lat -90..-63.27, which **starts** `[180,-84.71], [180,-90], [-180,-90], [-180,-84.71], [-179.94,-84.72], …`
and runs east all the way round back to `[180,-84.71]`. I.e. the pole is enclosed by walking down the 180° meridian to -90,
along the -90 "edge" to -180, and up again — the cartesian (plate carrée) trick. Fiji and Chukotka (Russia) are already **cut at ±180**
RFC-style (parts ending at exactly 180 and -180). The antimeridian library describes the same pole closing: "we create two new
points, one on each antimeridian … This produces a single valid GeoJSON polygon that encloses the pole in a cartesian visualization."

### deck.gl

`wrapLongitude` (core Layer prop, default false; docs/api-reference/core/layer.md): "When enabled on PathLayer, PolygonLayer and
GeoJsonLayer, the paths/polygons are interpretted such that the connection between any two neighboring vertices is drawn on the
shorter side of the world, and split into two if it crosses the 180th meridian. Note that this introduces CPU overhead at runtime.
When working with static data, it is recommend that you preprocess the features offline". Only for LNGLAT.

### Recommendation for VL.Globe (my reading; not verified against VL.Globe's code here)

1. Accept all three input forms and normalise once on the CPU when the geometry changes (not per frame):
   (a) RFC-cut parts at exactly ±180 — draw as-is; on a sphere the two cut edges coincide, so **do not stroke cut edges**
   (outline only the non-±180, non-±90 segments) — MapLibre #9354 shows the stroke artefact otherwise;
   (b) unwrapped longitudes beyond ±180 (MapLibre's advice, geojson-vt's world copies) — on a sphere just compute sin/cos of the
   raw longitude: no clipping or copying is needed, which avoids #6248's double drawing entirely;
   (c) a jump > 180° between neighbours — opt-in "shortest side" as deck.gl's `wrapLongitude`, since geojson-vt takes it literally
   and a default would break legitimate world-spanning rings like Antarctica.
2. Pole polygons: recognise the Natural-Earth form (a ±180 edge going to ±90): triangulate in lon/lat (the plate-carrée ring is
   valid there), then project to the sphere — the -90 edge collapses to the pole. Do **not** clamp latitude to Mercator 85.05° for
   vector geometry on the globe (geojson-vt does, which is the cause of MapLibre's polar bugs #6072/#9354).
3. Report what cannot be drawn (the user's rule): e.g. a ring that both jumps >180° and is not closed via ±90 — Error pin message.

Unverified: the exact pixel behaviour of MapLibre on a globe for Natural-Earth Antarctica today (not run); deck.gl's angle sense
(derived from the shader, not documented); VL.Globe's current handling (not inspected).

## Addendum (2026-12-23): what the point style is called

| Library | Name | Shapes | Size unit | Default |
|---|---|---|---|---|
| MapLibre | `circle` layer; `symbol` layer for icons | circle only; symbol: sprite images (SDF tintable) | circle-radius px | radius 5 |
| OpenLayers | Style `image`; `CircleStyle` is a subclass of `RegularShape`; `Icon` | polygon of `points` sides, star (`radius2`), `angle` | radius | circle, 5 |
| Leaflet | `Marker` (icon) vs `CircleMarker`; `Circle` in metres | pin icon / circle | CSS px | pin; radius 10 |
| ArcGIS JS | SimpleMarkerSymbol; 3D IconSymbol3DLayer | circle, square, cross, x, diamond, triangle, path | pt | circle, 12 pt |
| QGIS | Marker symbol, "Simple marker" layer | 37 MarkerShape values; SVG, font, raster markers | mm, pt, px, metres, map units | simple marker |
| CesiumJS | PointGraphics vs BillboardGraphics | point / image | pixelSize px | 1 px |
| deck.gl | ScatterplotLayer ("renders circles") vs IconLayer | circle only; icons as masks | radiusUnits metres | radius 1 |
| Mapsui | SymbolStyle | Ellipse, Rectangle, Triangle | Pixel or WorldUnit, 32 px x scale | Ellipse |
| OGC SLD | PointSymbolizer / Graphic / Mark (WellKnownName) | circle, square, triangle, star, cross, x | px | square |
| kepler.gl | "Point" layer | not covered | radius, "Fixed radius to meter" | - |

Sources: maplibre.org/maplibre-style-spec/layers, openlayers.org apidoc (RegularShape, Style), leafletjs.com/reference.html,
developers.arcgis.com SimpleMarkerSymbol, docs.qgis.org symbol_selector + pyqgis Qgis.MarkerShape, cesium.com PointGraphics /
BillboardGraphics, deck.gl scatterplot-layer / icon-layer, github.com/Mapsui/Mapsui SymbolStyle.cs, GeoServer SLD
pointsymbolizer, docs.kepler.gl point layer. Most call it a Marker, Point or Symbol; only MapLibre and deck.gl say "circle",
for the circle alone, with an icon layer beside it.
