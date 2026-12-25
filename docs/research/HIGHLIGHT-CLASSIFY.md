# Highlight and Classify - a survey for phase 2, step 1 (2026-12-25)

Step 1 of phase 2 ([../DESIGN-DATAVIZ.md](../DESIGN-DATAVIZ.md) section 5) is decided: a **highlight** of the
picked feature, first as an overlay drawing it again over its layer, and a **`Classify`** node (quantile, jenks, sqrt,
log) whose breaks feed `StyleByValue` and a legend. This survey goes below [DECKGL-GAP.md](DECKGL-GAP.md) (A3, A9, D5,
D8) and [DATAVIZ-LAYERS.md](DATAVIZ-LAYERS.md) 2.3 (kepler.gl's scale table), which are not repeated. Every fact has a
URL or a path. "[inferred]" marks a conclusion drawn here, not read in a source.

What VL.Globe has today, for the reader (repo paths):
- `Pick [Globe]` (`src/VL.Globe/GlobePickNode.cs`): geometry on the CPU over the layers wired into its own `Input`,
  returns the topmost `Feature`, `Features`, `Layer`, `Coordinate`. No feature id reaches the GPU.
- `StyleByValue` (`src/VL.Globe/StyleByValueNodes.cs`): `t = clamp((v - Min) / (Max - Min))`, and `Colors` is a
  **continuous** ramp evenly spaced over Min..Max (`StyleValues.Ramp(fills, t)`), not classes. Looks are computed on
  the CPU per feature and written into GeoJSON properties.
- The style engine compiles `step` (`src/VL.Globe/Engine/Styling/StyleExpressionCompiler.cs`), but has no
  `feature-state` (no match for it under `src/`).

## 1. Highlight

### 1a. Mechanism and defaults per library

| library | mechanism | default look | hover / click |
|---|---|---|---|
| **deck.gl** | Same draw call. Each vertex carries its picking colour; the vertex shader compares it with the uniform `highlightedObjectColor` (`isVertexHighlighted`), the fragment shader blends: `vec3 blendedRGB = mix(color.rgb, picking.highlightColor.rgb, highLightRatio);` (luma.gl `modules/shaders/src/modules/engine/picking/picking.ts`, https://github.com/visgl/luma.gl/blob/master/modules/shaders/src/modules/engine/picking/picking.ts); deck.gl injects `color = picking_filterHighlightColor(color);` (https://github.com/visgl/deck.gl/blob/master/modules/core/src/shaderlib/picking/picking.ts). No redraw of geometry, one uniform changes | `highlightColor` "Default: `[0, 0, 128, 128]`" - navy at half alpha blended over whatever the layer drew: fill, stroke, point, extrusion, text alike (https://deck.gl/docs/api-reference/core/layer) | `autoHighlight` "Default: `false`" - "current object pointed by mouse pointer (when hovered over) is highlighted"; click = the app sets `highlightedObjectIndex` ("If specified, overrides the effect of `autoHighlight`"; `-1` highlights nothing). `highlightColor` may be a function, "called with a pickingInfo object when the hovered object changes" (same page) |
| deck.gl `MVTLayer` | as above, by id across tiles | same | `highlightedFeatureId` "Default: `null`"; `uniqueIdProperty` "Needed for highlighting a feature split across two or more tiles if no feature id is provided" (https://deck.gl/docs/api-reference/geo-layers/mvt-layer) |
| **kepler.gl** | **Flat GeoJSON: an overlay layer** - a second `GeoJsonLayer` whose data is the hovered feature alone, `// always draw outline` `stroked: true, filled: false`, line colour = `highlightColor` (kepler.gl `src/layers/src/geojson-layer/geojson-layer.ts`, "hover layer", https://github.com/keplergl/kepler.gl/blob/master/src/layers/src/geojson-layer/geojson-layer.ts). Extruded GeoJSON: deck.gl's `autoHighlight` with `HIGHLIGH_COLOR_3D` (same file) | `DEFAULT_HIGHLIGHT_COLOR: RGBAColor = [252, 242, 26, 255]` (yellow, `src/constants/src/layers.ts`); `HIGHLIGH_COLOR_3D: RGBAColor = [255, 255, 255, 60]` (white tint, `src/constants/src/default-settings.ts`), https://github.com/keplergl/kepler.gl/tree/master/src/constants/src | hover on by default: `autoHighlight: !brush.enabled` (`src/layers/src/base-layer.ts`); click pins the tooltip ("click a point to pin the tooltip info to the map", https://docs.kepler.gl/docs/user-guides/g-interactions) |
| **MapLibre GL JS** | Two patterns, both in its examples. (1) `feature-state`: `map.setFeatureState(..., {hover: true})` and in paint `['boolean', ['feature-state', 'hover'], false]` (fill-opacity 1 vs 0.5) (https://maplibre.org/maplibre-gl-js/docs/examples/create-a-hover-effect/). (2) A second layer and a filter: `map.setFilter(SELECTED_LAYER_ID, ['in', ['id'], ['literal', ids]])`, the layer starting with `['in', ['id'], ['literal', []]]` (`test/examples/select-features-with-boxzoomend-callback.html`, https://github.com/maplibre/maplibre-gl-js/blob/main/test/examples/select-features-with-boxzoomend-callback.html) | none built in; the look is whatever the style says | the examples use (1) for hover, (2) for a selection. Limits of (1): needs `feature.id` - from the data, `promoteId` ("A property to use as a feature id (for feature state)") or GeoJSON `generateId` (default `false`) (https://maplibre.org/maplibre-style-spec/sources/); "`["feature-state"]` can only be used with paint properties that support data-driven styling" (https://maplibre.org/maplibre-style-spec/expressions/) - so not in filters or layout (text-size, icon-image). No page found saying which pattern is recommended |
| **ArcGIS Maps SDK for JS** | `layerView.highlight(target, options)` returns a handle; named **highlight sets** in `view.highlights` (since 4.32) | `default`: `{ name: "default", color: "cyan", haloOpacity: 1, fillOpacity: 0.25, shadowColor: "black", shadowOpacity: 0.4, shadowDifference: 0.2}`; `temporary` ("pre-configured for common use cases such as hovering"): `{ name: "temporary", color: "yellow", haloOpacity: 1, fillOpacity: 0.25}`. `color` = "The color of the highlight fill", `haloColor` = "The color of the halo surrounding the highlight", `fillOpacity` "@default 0.25"; shadows in a 3D SceneView, `default` set only (`@arcgis/core@5.0.19` `views/support/HighlightOptions.d.ts`, https://cdn.jsdelivr.net/npm/@arcgis/core@5.0.19/views/support/HighlightOptions.d.ts; https://developers.arcgis.com/javascript/latest/references/core/views/support/HighlightOptions/) | two sets out of the box: cyan for a selection, yellow for hover |
| **CesiumJS** | no automatic highlight; the official sample sets it per feature. With silhouettes supported: a post-process silhouette stage, `Cesium.Color.BLUE` on hover, `Cesium.Color.LIME` on click, `length = 0.01`; otherwise the feature's own colour: `pickedFeature.color = Cesium.Color.YELLOW` (hover), `Cesium.Color.LIME` (click), the original colour cloned and restored (`packages/sandcastle/gallery/3d-tiles-feature-picking/main.js`, https://github.com/CesiumGS/cesium/blob/main/packages/sandcastle/gallery/3d-tiles-feature-picking/main.js) | sample-defined, not an API default | hover and click as two sets |
| **QGIS** | selection drawn by the renderer in the project's selection colour | `QColor( 255, 255, 0, 255 )` - "Default selection color" (`src/core/settings/qgssettingsregistrycore.cpp`, https://github.com/qgis/QGIS/blob/master/src/core/settings/qgssettingsregistrycore.cpp); per project ("choose the color to use for features when they are selected", https://docs.qgis.org/3.40/en/docs/user_manual/introduction/qgis_configuration.html); since 3.34 per layer: "Settings for overriding selection color and selection symbol for vector layers", for thin lines and gradient/raster symbols the default misses (https://changelog.qgis.org/en/entry/2545) | selection (click, box); no hover |
| **VL.Mapsui** (sibling) | **none**. Item 2.17 "highlight and explain what was clicked" was dropped 2026-12-06: built from existing nodes "the patch needed a FrameDelay (Pick reads the map the highlight goes back into), a highlight layer kept under the data so Pick would not hit it ... too roundabout"; "If hover highlighting is asked for, the way in is a style node, `StyleByKey`" (vl-mapsui `docs/PLAN-NODES.md` row 2.17; `docs/ROADMAP.md`) | - | - |

### 1b. What a highlight looks like, by kind of geometry

| kind | deck.gl | kepler.gl | ArcGIS | MapLibre (examples) | QGIS |
|---|---|---|---|---|---|
| point | marker tinted navy 50 % | overlay outline, same radius, yellow | halo + 25 % fill, cyan | style-defined | yellow |
| line | line tinted | overlay line, yellow | halo, cyan | style-defined | yellow (thin lines: the 3.34 override exists for them) |
| polygon | fill and outline tinted | **outline only**, unfilled, yellow | cyan halo, fill at 25 % | fill opacity 0.5 -> 1 | yellow fill |
| extruded polygon | whole prism tinted | white at 60/255 over the prism (no overlay) | halo + fill + shadow (3D) | style-defined | - |
| label | text tinted (TextLayer is a layer like the others) | - | - | `text-color` by feature-state works (paint); `text-size` not (layout) | - |

Common ground [inferred from the two tables]: a **bright colour** (yellow or cyan) dominates; a polygon is shown by
its **outline/halo**, its fill kept readable underneath (kepler unfilled, ArcGIS 25 %); hover and selection are
**two sets** with two colours (ArcGIS yellow/cyan, Cesium blue/lime); extruded shapes are tinted, not outlined.

### 1c. What the overlay means in VL.Globe [inferred, from the code above]

- Cost: the overlay is a FeatureLayer of one feature; re-tiling one feature on each change of hover is cheap (the
  re-tiling cost noted in DESIGN-DATAVIZ section 5 is per layer, proportional to its features).
- No cycle beyond today's: `Pick` reads only the layers wired into its own `Input`; wire the data layer there and the
  overlay layer only into GlobeWindow's Input (after the data, so on top) and Pick never hits the overlay - the
  problem VL.Mapsui met disappears because Pick here takes layers, not the map.
- Polygons: an outline only (kepler.gl's choice) avoids drawing a translucent fill twice over the original.
- Extruded: a second prism on the same geometry z-fights; kepler.gl and deck.gl tint instead. An overlay can draw the
  outline of the roof ring at the extrusion's height, or a prism a few centimetres larger - to be tried offscreen.
- Labels: a highlighted label drawn again collides with its original (LabelStyle's Allow Overlap off hides one);
  overlay labels need Allow Overlap on, or no label in the highlight.
- Vector tiles: Pick returns a tile's feature, its geometry clipped to the tile; a building across two tiles is
  highlighted in part - deck.gl's `uniqueIdProperty` problem. The GPU route (a highlighted id as a uniform, deck.gl's
  way) is the later step that removes it, and the same plumbing as GPU filtering (DECKGL-GAP D4).

## 2. Classification

### 2a. Methods x libraries (names as each spells them)

| method | QGIS graduated | ArcGIS JS | kepler.gl | deck.gl aggregation | d3-scale | simple-statistics |
|---|---|---|---|---|---|---|
| equal interval | "Equal Interval" | `equal-interval` | `quantize` | `quantize` (default) | `scaleQuantize` ("divided into uniform segments") | `equalIntervalBreaks` |
| quantile | "Equal Count (Quantile)" | `quantile` | `quantile` | `quantile` | `scaleQuantile` | `quantile` / `quantileSorted` |
| natural breaks | "Natural Breaks (Jenks)" | `natural-breaks` | `jenks` | - | - | `jenks`, `ckmeans` |
| standard deviation | "Standard Deviation" | `standard-deviation` (+ `standardDeviationInterval`) | - | - | - | - |
| logarithmic | "Logarithmic Scale" (breaks) | normalization `log`, `natural-log` | `log` (size only) | - | `scaleLog` | - |
| square root | (Size assistant: Area, Flannery) | normalization `square-root` | `sqrt` (radius) | - | `scaleSqrt` | - |
| pretty / fixed / defined | "Pretty Breaks", "Fixed Interval" | `defined-interval` | - | - | - | - |
| manual | "Custom" (the renderer's initial method) | `manual` | `custom` | - | `scaleThreshold` | - |
| linear (continuous) | - | colour visual variable | `linear` (size) | `linear` | `scaleLinear` | - |

Sources: QGIS names in `src/core/classification/qgsclassification*.cpp` (e.g. `QObject::tr( "Natural Breaks (Jenks)" )`,
https://github.com/qgis/QGIS/tree/master/src/core/classification) and the manual's list ("Equal Count (Quantile): each
class will have the same number of elements", https://docs.qgis.org/latest/en/docs/user_manual/working_with_vector/vector_properties.html);
ArcGIS `type ClassificationMethod = "equal-interval" | "manual" | "natural-breaks" | "quantile" | "standard-deviation" | "defined-interval"`,
`type NormalizationType = "field" | "log" | "percent-of-total" | "natural-log" | "square-root"` (`renderers/types.d.ts`,
https://cdn.jsdelivr.net/npm/@arcgis/core@5.0.19/renderers/types.d.ts); kepler.gl and deck.gl: DATAVIZ-LAYERS 2.3 and
1 (https://deck.gl/docs/api-reference/aggregation-layers/hexagon-layer); d3: https://d3js.org/d3-scale/quantize,
https://d3js.org/d3-scale/quantile, https://d3js.org/d3-scale/threshold; simple-statistics: https://simple-statistics.github.io/docs/.

**Defaults.**
- QGIS: classes `<number>5</number>` (min 1, max 999) in `src/ui/qgsgraduatedsymbolrendererwidget.ui`; the mode
  combo is filled from a `QMap` of method names (`qgsgraduatedsymbolrendererwidget.cpp`), so name-sorted and the first
  entry is "Equal Count (Quantile)" [inferred]; the renderer itself starts as `QgsClassificationCustom`
  (`src/core/symbology/qgsgraduatedsymbolrenderer.cpp`).
- ArcGIS `smartMapping/renderers/color` createClassBreaksRenderer: `classificationMethod` "@default equal-interval",
  `numClasses` "@default 5" (https://cdn.jsdelivr.net/npm/@arcgis/core@5.0.19/smartMapping/renderers/color.d.ts).
  `statistics/classBreaks` lists no default; its example uses `classificationMethod: "quantile", numClasses: 5`.
- deck.gl Hexagon/Grid: `colorScaleType` 'quantize', `colorRange` YlOrRd 6 (DATAVIZ-LAYERS 1).
- kepler.gl: palette 'Global Warming', `DEFAULT_LAYER_COLOR_PALETTE_STEPS = 6` (`src/constants/src/default-settings.ts`).

### 2b. Algorithms and edge cases

**Quantile.** Three of the sources agree on **R type 7** (linear interpolation at `(n-1)p`):
- QGIS: `const double a = q * ( n - 1 ); ... Xq = ( 1 - r ) * _values[aa] + r * _values[aa + 1];` - the comment
  above it still says `q * (n+1)`, the code is type 7 (`qgsclassificationquantile.cpp`); the last break is the maximum.
- simple-statistics: "This implements the linear interpolation method (type=7 in R/numpy)" (`src/quantile_sorted.js`,
  https://github.com/simple-statistics/simple-statistics/blob/main/src/quantile_sorted.js).
- d3-array `quantile`: "uses the R-7 method ... the default for the R programming language and Excel"
  (https://d3js.org/d3-array/summarize); d3's quantile *scale* treats the domain "as a population of discrete values".
- MathNet.Numerics differs: `R8 = 8, Median = 8, Default = 8` and `Quantile` is "Approximately median-unbiased ... (R8)"
  (`src/Numerics/Statistics/QuantileDefinition.cs`, `Statistics.cs`, https://github.com/mathnet/mathnet-numerics) -
  matching QGIS would need `QuantileCustom(..., QuantileDefinition.R7)`.
- Duplicates: with many equal values two quantile breaks coincide and a class is empty; no source above merges them
  (QGIS's code shown has no such step) [the quantile code read]. kepler.gl's jenks pads repeated thresholds instead
  (below). A legend must then show the empty class or drop it - a decision (5).

**Natural breaks.** Jenks's goodness is the within-class sum of squared deviations (SDCM); there are three kinds of
implementation:
- *Fisher-Jenks dynamic programming*, exact, O(k n^2) time and two (n+1) x (k+1) matrices - QGIS
  (`matrixOne`, `matrixTwo` in `qgsclassificationjenks.cpp`). QGIS samples: `int mMaximumSize = 3000;` and "sample at
  least maximumSize values or a 10% sample, whichever is larger", min and max always kept (same file and `.h`).
- *Ckmeans.1d.dp* (Wang & Song, The R Journal 3/2, 2011, https://journal.r-project.org/archive/2011-2/RJournal_2011-2_Wang+Song.pdf):
  the same optimum, "improved runtime from O(kn^2) to O(kn log(n))" (https://simple-statistics.github.io/docs/#ckmeans).
  simple-statistics `ckmeans` throws "cannot generate more classes than there are data values" when k > n and
  returns one cluster when all values are equal (`src/ckmeans.js`, ISC licence). Its two k x n matrices are about
  12 bytes x k x n: 9 classes of 1 000 000 values is ~108 MB [inferred], so sampling still matters above ~10^5.
- *Heuristic*: kepler.gl's "Permutation-based Jenks natural breaks", permutations `44000000 / n` clamped to 10..1000;
  "Returns k-1 thresholds ... (or fewer when unique values < k)"; when `k >= uniqueValuesSize` "Each unique value is its
  own class" and the last threshold is repeated to k-1 (`src/utils/src/jenks.ts`,
  https://github.com/keplergl/kepler.gl/blob/master/src/utils/src/jenks.ts).
- Edge cases to decide: k > n (simple-statistics throws, kepler pads), fewer distinct values than k (kepler: one class
  per value), all equal (one class), NaN/missing (VL.Globe's rule: not drawn, counted - DESIGN-GIS-1 section 5, and
  must not enter the statistics). Ties never split across a break in an exact DP, as classes are runs of the sorted data.

**Logarithmic.** QGIS "Logarithmic Scale" offers "Handling of 0 or negative values": "no handling (faster)",
"discard (slower)", "prepend range (slower)", and labels a failure "invalid (0 or negative values in the data)"
(`qgsclassificationlogarithmic.cpp`). d3: "a log scale domain must be **strictly-positive or strictly-negative**; the
domain must not include or cross zero" (https://d3js.org/d3-scale/log). ArcGIS applies `log` as a normalization
before classing ("Computes the base 10 logarithm of the data value", `smartMapping/statistics/types.d.ts`).

**Square root.** A size channel, not a class method: d3 `scaleSqrt` = "the exponent 0.5", "equivalent to
`d3.scalePow(…).exponent(0.5)`" (https://d3js.org/d3-scale/pow); kepler.gl's radius is sqrt (DATAVIZ-LAYERS 2.3);
QGIS's size transformer: `case Area: mExponent = 0.5;` `case Flannery: mExponent = 0.57;`
(`src/core/qgspropertytransformer.cpp`, https://github.com/qgis/QGIS/blob/master/src/core/qgspropertytransformer.cpp);
ArcGIS Pro's "Flannery appearance compensation" enlarges large circles because readers underestimate them, circles only
(https://pro.arcgis.com/en/pro-app/3.4/help/mapping/layer-properties/proportional-symbology.htm). So "sqrt" = marker
**area** proportional to the value: radius between Min Size and Max Size by `sqrt(t)`.

**How breaks are written in a style.** MapLibre: `["step", input, output_0, stop_input_1, stop_output_1, ...]`
"Produces discrete, stepped results by evaluating a piecewise-constant function"; continuous: `["interpolate",
interpolation_type, input, stop_input_1, stop_output_1, ...]` (https://maplibre.org/maplibre-style-spec/expressions/).
k classes = k colours and k-1 inner breaks; d3's `scaleThreshold` has the same shape (k-1 thresholds, k range values).

## 3. Legends and colour ramps

**What each outputs for a legend.**
- ArcGIS `classBreaks()` -> `ClassBreaksResult { minValue, maxValue, classBreakInfos: ClassBreak[] }`, each
  `{ minValue, maxValue, label }`, the label "for use in the Legend"; a `HistogramBin` is `{ minValue, maxValue, count }`
  (`smartMapping/statistics/types.d.ts`). Counts per class come from the histogram, not the breaks.
- QGIS: one range per class, label format `"%1 - %2"`, precision 4, trim trailing zeroes off
  (`qgsclassificationmethod.cpp`), a Histogram tab "which shows an interactive histogram of the values" where breaks can
  be moved (QGIS manual, vector_properties).
- kepler.gl legend labels: `` `${labelFormat(invert[0])} to ${labelFormat(invert[1])}` ``, the open ends
  `Less than x` / `x or more` for threshold scales (`src/utils/src/data-scale-utils.ts`).
- d3: `quantile.invertExtent(value)` "Returns the extent of values in the domain [x0, x1]" per range value; `quantiles()`
  returns the thresholds (https://d3js.org/d3-scale/quantile).
- deck.gl: no legend widget (DECKGL-GAP A9); `onSetColorDomain` hands the domain out.
- The common legend [inferred]: per class a swatch, `lower - upper` (open ends optional), optionally a count; built
  from **breaks (k+1 values), colours (k) and counts (k)**.

**Ramps.**
- ColorBrewer: Apache 2.0 ("Copyright 2002 Cynthia Brewer, Mark Harrower, and The Pennsylvania State University",
  https://github.com/d3/d3-scale-chromatic/blob/main/LICENSE); "Sequential color schemes support a size *k* ranging from
  3 to 9" (https://d3js.org/d3-scale-chromatic/sequential). Used by default in deck.gl (YlOrRd 6) and VL.Globe's
  StyleByValue (YlOrRd 5); kepler.gl's palettes are "Uber or ColorBrewer colors" (DATAVIZ-LAYERS 2.2).
- viridis/magma: "mpl-colormaps by Nathaniel Smith & Stefan van der Walt", CC0
  (https://github.com/BIDS/colormap/blob/master/LICENSE.txt).
- QGIS: the project's default ramp, else `new QgsGradientColorRamp( QColor( 255, 255, 255 ), QColor( 255, 0, 0 ) )`
  white-to-red (`src/gui/symbology/qgsgraduatedsymbolrendererwidget.cpp`).
- Class count and ramp go together: a k-class scheme is a set of k colours, not k samples of a continuous ramp
  (ColorBrewer is discrete; d3 interpolates it "using uniform B-splines" for the continuous versions,
  https://github.com/d3/d3-scale-chromatic).

**.NET.** NuGet search for "jenks", "ckmeans", "natural breaks" finds no classification package
(https://azuresearch-usnc.nuget.org/query?q=jenks, ...?q=ckmeans, 2026-12-25). MathNet.Numerics has quantiles (R1-R9)
but no natural breaks, and VL.Globe does not reference it (`src/VL.Globe/VL.Globe.csproj`: VL.Core, VL.Stride.Runtime,
VL.Core.Skia, NetTopologySuite, NetTopologySuite.Features, BruTile). Sizes to write [inferred from the sources]:
quantile R-7 ~20 lines; equal interval ~5; log breaks ~20; standard deviation ~25; ckmeans ported from
simple-statistics (ISC, credit in the notices) ~150-200 lines; Fisher-Jenks from the paper ~60 (QGIS's is GPL - do not
copy it into an MIT/BSD package).

## 4. What vvvv gamma 8.0 already has (VL.CoreLib 2026.8.0, VL.Skia 2026.8.0 nuget packages)

| need | node, file (category) | gap |
|---|---|---|
| map a value between ranges | `Map (Range)`, `MapClamp (Range)`, `MapWrap`, `MapMirror` - `CoreLibBasics.vl`; help "Math/HowTo Convert or map a value from one range to another" | linear only |
| quantize to a step | `Quantize` - help "Math/HowTo Quantize values to a grid" | a grid, not data breaks |
| min, max, mean, sum | `Min`, `Max`, `Average` (Collections.Sequence) - help "Collections/HowTo Get the minimum and maximum value of a spread", "HowTo Get the mean of all values in a spread"; `Sum`, `Bounds` - `CoreLibBasics.vl`, `VL.Collections.vl` | no median, quantile, standard deviation |
| sort | `Sort`, `Sort (FormerIndex)`, `OrderBy`, `SortDescending (FormerIndex)` - `VL.Collections.vl`, help "Collections/HowTo Sort items in a spread" | - |
| histogram | `Histogram` (Input, Bin Count -> Output) in `GaussianSpread.vl`, canvas category Collections.Spread | equal bins only |
| colour between two | `Lerp`, `LerpHSLA`, `LerpHSVA` (Color.RGBA) - help "Color/HowTo Interpolate Between Two Colors Linearly" | two colours, no named ramps |
| resample a spread | `ResampleLinear`, `ResamplePoint`, `ResampleBSpline`, ... - `VL.Spreads.Resample.vl` | could sample a ramp at k points |
| gradients for a legend | `LinearGradient`, `RadialGradient`, `SweepGradient` (Skia shaders) - `VL.Skia.vl` | drawing only |

No quantile, median, natural breaks, ColorBrewer/viridis palette or legend node was found in either package (grep of
`Name="..."` in their `.vl` files for Quantil, Percentil, Median, Gradient, Palette, Classif). A legend is drawable today
with Skia's Rectangle and Text from three spreads.

## 5. Open design questions, each with a recommendation

**H1. A node, or a pin on FeatureLayer?** Recommend a node, **`Highlight [Globe.Layers]`**: Input (Feature or
Spread<Feature> - Pick's `Output` or `Features`), Style (GlobeStyle, unwired = the default below), Enabled; output a
GlobeLayer to put after the data in GlobeWindow's Input. It is the decided overlay, keeps FeatureLayer unchanged,
works for Pick's hits on VectorTiles and Geometry too, and leaves Pick's input free of it (1c). A `Highlight` pin on
FeatureLayer belongs to the later GPU route (id uniform), not to this one.

**H2. Hover and click, both?** Both, as two instances (ArcGIS's `temporary`/`default`, Cesium's blue/lime): one fed by
Pick continuously, one by Pick through an S+H on click - the pattern Pick's tooltip already teaches. No hover/click
mode pin. The help shows the two together.

**H3. Default look.** Recommend kepler.gl's for flat shapes: yellow `#FCF21A` outline, 2 px, no fill on polygons;
points the marker's size + a yellow ring; lines a yellow line a little wider than the original; a second default colour
is not needed (the user sets the click one, e.g. cyan, ArcGIS's `default`). Extruded: try a yellow outline of the roof
ring offscreen before deciding against a tint.

**H4. Labels in the highlight?** Recommend none by default (the overlay redraws geometry; a label drawn twice collides).

**C1. Inputs.** Recommend **`Classify [Globe.Styles]`** over a `Spread<float>`/`Spread<double>` **Values** - the vvvv
idiom and the instanced path's channels (DESIGN-DATAVIZ section 5) - plus `Method`, `Classes`, Enabled; with features,
the values come from VL.NetTopologySuite's attribute nodes in a ForEach (or a `Classify (Features)` variant taking
Input + Attribute, if the help shows the ForEach is too roundabout). NaN and missing are skipped and counted.

**C2. Methods.** Recommend the enum `Quantile, Natural Breaks, Equal Interval, Logarithmic, Standard Deviation`
(QGIS's and ArcGIS's common set; manual breaks need no node - a spread wired straight into StyleByValue). **sqrt is not
a method**: it maps a value to a marker's size, so it belongs on StyleByValue as a `Scale` (Linear, Sqrt, Log) pin at
the end - d3's scaleSqrt / kepler's radius; Flannery left out (circles only). Say this to the maintainer plainly: the
decided list mixes classing (quantile, jenks) with scaling (sqrt, log).

**C3. Defaults.** Recommend **Quantile, 5 classes**: 5 is QGIS's and ArcGIS's default count and inside ColorBrewer's
3-9; quantile is QGIS's first entry and never leaves a class empty except at ties, so a dropped-in node shows five
colours on any data. (Equal interval is ArcGIS's renderer default and deck.gl's; natural breaks ArcGIS's raster
default - quantile is the one that reads well on skewed GIS counts.)

**C4. Outputs.** Recommend `Breaks` (k+1 values, min and max included, as ArcGIS's min/max per class and simple-
statistics' `equalIntervalBreaks` "1 longer than the number of classes"), `Counts` (k), `Labels` (k strings
"a - b", QGIS's format), `Min`, `Max`. Colours are not Classify's job (the next question).

**C5. How breaks feed StyleByValue.** Its `Colors` is a continuous ramp over Min..Max; classes need steps at uneven
breaks. Recommend a **`Breaks` pin added last on StyleByValue** (link-safe, VL.Mapsui gets it next round): when wired,
`Min`/`Max` are ignored and a feature takes `Colors[i]` of its class i (MapLibre `step`), the sizes and widths stepped
the same way; with k+1 breaks and not k colours, the colours are resampled to k. Alternative: a separate
`StyleByClass` node - one more node with the same pins but one, so not recommended.

**C6. Algorithm and large n.** Recommend ckmeans (exact, the same optimum as Fisher-Jenks, O(kn log n)), ported from
simple-statistics with its ISC notice; above ~100 000 values a deterministic sample keeping min and max, as QGIS (3000
or 10 %); quantile R-7 (QGIS, numpy, d3, simple-statistics - not MathNet's default R8). k > distinct values: one class
per distinct value and fewer breaks, said in an Error/Message output, not padded (kepler pads; a legend of repeated
classes misleads). Logarithmic with values <= 0: QGIS's "discard" with a count in the message.

**C7. A ramp node?** Recommend yes, small: **`Palette [Globe.Styles]`** (Name enum of the
sequential and diverging schemes plus viridis/magma, Count 3-9 -> Spread<RGBA>), ColorBrewer's discrete sets
(Apache 2.0 notice) and viridis sampled (CC0). It serves StyleByValue, StyleByCategory and a legend; vvvv has only
two-colour Lerp. The legend itself stays a help patch (Skia Rectangle + Text over Breaks, Colors, Counts), as DECKGL-GAP
A9 proposed, until the maintainer asks for a node.

**C8. Where Classify lives.** VL.Globe now (Globe.Styles), as StyleByValue; VL.Mapsui and a 2D map need the same node -
a candidate for VL.NetTopologySuite or a shared place later; the numeric core (`Breaks(values, method, k)`) kept free
of Globe types so it can move.
