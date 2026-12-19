# Hillshade — design (2026-12-17)

The user, 2026-12-17, after looking at `Terrain\HowTo Raise the ground with terrain` (OpenStreetMap on
Mapterhorn): "贴上地图之后，开起来特别平，没有地形的立体的感觉，所以别的系统都是怎么做的？"

**Why it is flat.** Terrain raises the ground, but nothing shades it: every slope has the map's own
colour whether it faces the light or not, so relief shows only in silhouettes. OpenStreetMap's standard
tiles carry no relief shading of their own (they are drawn for a flat map).

## 1. How others do it (read 2026-12-17)

| system | where the relief comes from | source |
|---|---|---|
| MapLibre GL JS | terrain is not lit; a **`hillshade` style layer** computed on the client from a `raster-dem` source, drawn over the map like any layer | style spec `layers#hillshade`; `src/shaders/glsl/hillshade_prepare.fragment.glsl`, `hillshade.fragment.glsl`; `src/webgl/draw/draw_hillshade.ts`, `src/webgl/program/hillshade_program.ts` |
| MapLibre GL JS | also a `color-relief` layer: a colour per elevation (`color-relief-color`, an expression of `["elevation"]`) | style spec `layers#color-relief` |
| CesiumJS | real lighting: `Globe.enableLighting` (default false), "Enable lighting the globe with the scene's light source"; `lambertDiffuseMultiplier` 0.9; terrain can carry vertex normals (`requestVertexNormals`, default false) | cesium.com ref-doc `Globe`, `CesiumTerrainProvider` (1.148.1) |

MapLibre's hillshade, as read:
- Paint: `hillshade-exaggeration` 0–1, default **0.5** ("Intensity of the hillshade"); `-illumination-direction`
  default **335**° (0 = the top of the viewport for anchor `viewport`, north for `map`); `-illumination-altitude`
  default **45**°; `-illumination-anchor` default **`viewport`**; `-shadow-color` #000000, `-highlight-color`
  #FFFFFF, `-accent-color` #000000; `hillshade-method` `standard` (default, "the legacy hillshade method"),
  `basic` (GDAL's default), `combined`, `igor` ("tries to minimize effects on other map features beneath"),
  `multidirectional`.
- Prepare pass: a Sobel kernel over the DEM, divided by 8 pixel sizes, **boosted below zoom 15** by
  `2^((15 - z) * f)`, f = 0.4 / 0.35 / 0.3 (z < 2 / < 4.5 / else), z = the DEM tile's `overscaledZ`.
- Draw: the slope divided by `cos(latitude)` (Mercator), then the method. The anchor `viewport` adds the
  map's bearing to the direction (`hillshadeUniformValues`).

## 2. The prototype (branch `design/hillshade`, offscreen only)

Built the way every raster layer is drawn (ROADMAP 6c, "one architecture"): a hillshade layer is a
`Raster` pass of `GlobeVector.sdsl` on each shown globe tile's ground grid, `GvRaster` 2. The heights are
terrain's DEM, already on the GPU (`GvDem`, the item's `DemRect`); the shader runs GL JS's prepare and
draw arithmetic per pixel (`HillSlope`, `Hillshade`): standard, basic, combined and igor; colours
premultiplied, at the layer's opacity. Files: `shaders/GlobeVector.sdsl`, `Engine/Gpu/Hillshade.cs`
(the paint with the spec's defaults), `GpuVectorTiles.AddHillshade`, `VectorRenderer` (its draw).
Probe switches: `VLGLOBE_HILLSHADE=1`, `_METHOD`, `_INTENSITY`, `_ANCHOR=map`.

What the probes showed (`tools/Probe-View.ps1`, pictures in `docs/hillshade/`):
- **Matterhorn**, the help patch's view `#11.9/45.9763/7.6586/-30/60`: [matterhorn-variants.jpg](hillshade/matterhorn-variants.jpg)
  — without; standard 0.5 (MapLibre's default); standard 0.3; igor 0.5; basic 0.5. The relief is plain in
  all; MapLibre's default darkens a light OpenStreetMap a lot; basic (GDAL's) is far too hard there.
- **Hong Kong** `#13.2/22.27/114.165/20/55`: [hong-kong-variants.jpg](hillshade/hong-kong-variants.jpg) —
  the hills show, the streets and labels stay readable.
- Light direction checked top-down at the Matterhorn (`#13/…/0/0`, anchor map): its north faces lit, its
  south faces dark, for light from 335°.

Found on the way (NOTES.md 2026-12-17):
1. **Thin dark lines along every tile edge**: the ground grid's skirts (walls under each edge, for the
   opaque ground's cracks) were shaded a second time over the surface. Found by drawing a constant
   translucent red: the lines were the pixels covered twice. Under a hillshade the skirts are left flat
   (no area); the clip is exact (no half-pixel margin), as an overlap is a dark seam.
2. **The boost's zoom**: GL JS boosts by its DEM tile's zoom, which matches the screen's. Ours is
   terrain's DEM, two levels coarser than the globe tile, so the same formula boosted 1.5x harder.
   The zoom is the globe tile's (GL JS's zoom = ours − 1): the same boost at the same view.

Left as known differences: our DEM is the terrain's (`L − 2`), 4x coarser than GL JS's hillshade at
the same view, so the shading is softer at street level; a few pixels at tile corners keep a sample
unshaded (to be checked under vvvv's MSAA); the cost (nine bilinear samples = 36 loads a pixel) is
not measured in vvvv yet.

## 3. As a node — for the user to decide

Following the node-design skill: a layer (one job: shade the relief), in `Globe.Layers`, composed in
`Group` over the basemap; it fetches nothing itself in shape A, so Enabled defaults ON (as Geometry).

| pin | type | default | from |
|---|---|---|---|
| `Intensity` | float 0–1 | 0.5 | `hillshade-exaggeration` (renamed: "Exaggeration" is terrain's height factor already) |
| `Direction` | float, **cycles** | 0.9306 (335°) | `-illumination-direction`; the family's angles are cycles |
| `Altitude` | float, cycles | 0.125 (45°) | `-illumination-altitude` (basic, combined) |
| `Anchor` | enum Viewport / Map | Viewport | `-illumination-anchor` |
| `Shadow Color`, `Highlight Color`, `Accent Color` | Color4 | black / white / black | the spec |
| `Method` | enum Standard / Basic / Combined / Igor | Standard | `hillshade-method` (Multidirectional later) |
| `Opacity`, `Name`, `Enabled` | | 1, "", true | every layer has the three |
| out: `Output`, `Success`, `Error Message` | | | the family's outputs |

**The question: where do the heights come from?**
- **A. The window's Terrain** (as the prototype). Nothing more to fetch; works only when the window has
  terrain on. Without it the node must say so on itself ("no terrain on the globe") — but the layer does
  not own the window, and the dependency is invisible in the patch (skill 1a).
- **B. A `Terrain` input of its own** (MapLibre's shape: a hillshade layer names its `raster-dem` source).
  Wire the same `Mapterhorn` node to the window and to Hillshade and they share one set of DEM tiles; wire
  it only to Hillshade and a flat globe is shaded too (a plain 2D-looking map with relief, MapLibre's
  commonest use). The dependency is a link a reader sees. Costs more work: DEM tiles for the shown globe
  tiles without raising them, and (later) a finer DEM than terrain's for street level.
- Recommended: **B**. A is the prototype and would be thrown away.

**Decided 2026-12-17: B** (the user: "走B"). Built: `Hillshade [Globe.Layers]` (`HillshadeNode.cs`), pins as the table
above (Altitude, Anchor and the three colours optional), Enabled on, "no Terrain connected" on the node when none is.
`GpuVectorTiles.ShadeTiles`: the globe's own TerrainTiles when the layer names the same source (probe: pixel-identical
to the prototype, largest difference 3/255), else one of its own, stepped once a frame and dropped a second after no
layer names it. The DEM atlas is keyed by source and tile (`DemTile.Pyramid`): two sources' tiles of one key took one
slice (`HillshadeFacts.Two_sources_...`, fails on the old keying). On a smooth globe it draws a plain shaded-relief map.
Default look: the spec's (standard, 0.5), by the family's rule; the help patch `Terrain\HowTo Shade the relief`.

## 4. How it is laid over the map (the user, 2026-12-17: "地图底图层也应该能够看清楚才行")

MapLibre draws a hillshade as an ordinary translucent layer: premultiplied colour **over** the map,
`result = shade + map x (1 - alpha)`. Its standard method's alpha is `sin(slope) x intensity`, near 1 on steep
ground, so a steep slope is painted nearly black (shadow) or nearly white (highlight) and the map under it goes:
black darkens it, white washes its colours and labels out.

Prototyped beside it, behind a switch: **multiply** - the shade laid over a neutral grey, and that grey scales the
map's own colours (`2 x src x dst`, 0.5 leaves the map as it is; a pipeline of its own, blend DestColor / SrcColor).
Shadows darken and highlights brighten the map's colours instead of covering them. Not MapLibre's (it has no blend
property); an option, not the default until the user says. (How desktop GIS blends a hillshade is not surveyed yet.) [blend-variants.jpg](hillshade/blend-variants.jpg): without; over 0.5; multiply 0.5; over 0.3;
multiply 0.3; over igor 0.5 - multiply keeps lakes, borders and labels readable on the lit side, the shaded side keeps
its colour.

Also open: the default look (MapLibre's 0.5 standard is heavy on OpenStreetMap; the spec's defaults
are the family's rule, the help patch could show 0.3 or igor); and a style's own `hillshade` /
`raster-dem` layers in VectorTiles (MapLibre styles such as outdoor maps carry one), which would draw
through this same pass.

## 5. Survey: where a hillshade goes in a vector style, and who offers blend modes (2026-12-17)

The user asked for a round of other libraries ("学习一轮其他的库"). Each line was read at its source on 2026-12-17.

**Placement.** Every real style read keeps the hillshade low:
- above the land fills, under roads, buildings and labels:
  - VersaTiles inserts it "after the last fill/raster/background layer so it renders on top of land fills but below
    streets, buildings, and labels" (versatiles-style `src/features/hillshade.ts`);
  - Mapbox's own example uses `'slot': 'bottom'`; Standard's bottom slot is "Above polygons (land, landuse, water, etc.)";
  - MapTiler Terrain puts a pre-shaded raster after landcover, at 0.15 opacity;
- even under water: OpenStreetMap Americana (`src/layer/index.js`), off by default;
- just above `background`: Liberty and OSM Liberty (Natural Earth relief, faded out by z7), swisstopo.

None puts it above 3D buildings. In MapLibre a layer after a `fill-extrusion` is drawn with depth off, over the
buildings ("layers drawn above 3D layers use the painter's algorithm", `frame_render_context.ts`): the defect our
probe showed (a Hillshade over a whole VectorTiles shades Liberty's buildings and labels by the ground's slope).

**Inserting into a style from outside**, four ways:
1. `addLayer(layer, beforeId)` (MapLibre, Mapbox): needs the style's ids.
2. By type (VersaTiles): after the leading background, fill and raster layers.
3. Named slots the style offers (Mapbox v3 `slot`: bottom, middle, top).
4. Blend instead of insert (ArcGIS sample `intro-blendmode-layer`): the hillshade at the bottom, the vector basemap
   over it with `blendMode: "multiply"`. In 3D this multiplies buildings by the ground's shade under them on screen:
   it does not fit a globe with buildings.

**Blend modes per layer:**
- ArcGIS `blendMode`: 31 values, default `normal`; a GroupLayer blends in isolation.
- QGIS: 13 modes, Multiply among them. Its training manual lays a hillshade over a DEM at 50 % opacity, not multiply.
- deck.gl: raw GPU `parameters` (deprecated on master).
- Mapbox: only an experimental `line-blend-mode` (default, multiply, additive).
- MapLibre: none. CesiumJS: none (alpha, brightness and the like).

So `Blend Mode` = Normal (default) / Multiply follows ArcGIS's names and Skia's `SKBlendMode.Multiply`. Normal is
the default, as in ArcGIS and as MapLibre draws every layer.

## 6. Under Roads: a hillshade inside a vector style (built 2026-12-17, replaced by section 8 the same day)

`VectorTiles` takes an optional `Under Roads` input. Its layers (a Hillshade, or raster tiles) are drawn inside the
style, before the style's first road, building or label layer. That is Mapbox's bottom slot, "Above polygons (land,
landuse, water, etc.)". The rule (`GpuVectorTiles.IsRoadBuildingOrLabel`):
- type `symbol` or `fill-extrusion`;
- or source layer `transportation` / `building` (OpenMapTiles), `streets...` / `buildings` (Shortbread),
  `road` / `building` (Mapbox), `roads` / `buildings` (Protomaps).

VersaTiles' rule, after the leading background, fill and raster layers, was tried first. In Liberty it stops at
index 3 (`park_outline`, a line), and the land fills after it (residential, wood, grass, ...) covered the hillshade:
in the probe the difference was nearly invisible. With the new rule, in Liberty the hillshade lands after
`aeroway_fill` (index 19), under the first tunnel casing.

The wiring is visible in the patch: the Hillshade goes into VectorTiles' pin, not into the Group. No node reaches
into another, and the user names no layer id. A style's own `hillshade` layer (MapLibre's native way) needs a
`raster-dem` source the style reader does not parse yet: a later step.

[under-roads.jpg](hillshade/under-roads.jpg), the Peak, Hong Kong, `#14.5/22.268/114.152/20/55`:
1. without;
2. over the whole style (roads, paths and labels shaded too);
3. Under Roads, Normal;
4. Under Roads, Multiply.

In 3 and 4 the roads, paths and labels stay crisp over the relief.

## 7. Survey: where node and layer tools put a blend mode and an insertion point (2026-12-17)

The user: "好像没有见过这么设计节点的", and then "还有节点的混合方式的节点，你能再搜索一圈么". Every line below is
quoted at its source.

**Where the blend mode lives.**
- *vvvv 8.0's own packs* (read in the packs):
  - Skia: on the drawing node's Paint, through `SetBlendMode` (pin `Blend Mode`, `SKBlendMode`). `HowTo Compose images`:
    "The resulting image is multiplied on top of the Background image using a blend mode". `Group` has no blend pin.
  - Stride: `Blend State` is a pin of each renderer (QuadRenderer, LineRenderer, FullscreenQuadRenderer, ...).
  - TextureFX: a `Blend` mixer of two textures with `Blend Operation`.
- *Layer lists* put it on the layer:
  - Notch Render Layer, "Layer Blend Mode: How this layer will blend the rest of the node system";
  - QGIS, "Blending modes can be applied on layers and features"; a group "Render Layers as a Group" blends as one;
  - Jitter jit.gl.layer, "blend: The named blending mode";
  - ArcGIS `blendMode` (section 5).
- *Node compositors with A/B inputs* put it on the combining node:
  - TouchDesigner Composite TOP, "Operation";
  - Nuke Merge, "operation", default "over";
  - Houdini COP Blend, "Mode";
  - Blender Mix and Alpha Over;
  - Unity Shader Graph Blend, "Mode".

VL.Globe composes a layer list (Group, first at the bottom; no A/B pairs), as Skia does. So the blend mode belongs on
the layer: Hillshade's `Blend Mode`, named as Skia's pin. Its own enum (Normal, Multiply), not `SKBlendMode`: 29
values the GPU path would not draw, and Normal reads plainer than `SrcOver`.

**Placing a layer inside another, prebuilt one:**
- *The layer names its place*: Mapbox `slot`, "The slot this layer is assigned to ... it will be placed at that
  position in the layer order". Standard's middle slot is "Above land, water, and terrain but below roads, buildings,
  and labels". Notch's Composition Order and Jitter's `layer` number are a numeric version.
- *A container with an input in the middle of its stack*: not found in any tool. That is what VectorTiles'
  `Under Roads` was.
- *Split the container*: node compositors (wire into another Merge), QGIS groups.

Mapbox's slot is the only documented way to put one layer between a prebuilt basemap's land and its roads.

## 8. Slot, as Mapbox's (decided 2026-12-17)

`Under Roads` on VectorTiles (section 6) was a container with an input in the middle of its stack. Section 7 found no
tool that does this, and the user had not seen nodes made this way. Replaced the same day, before any commit, by a
`Slot` pin on Hillshade (`LayerSlot`):
- `Top` (the default): drawn where it stands in the Group, over everything under it.
- `Middle`: drawn inside the nearest VectorTiles style under it in the Group, before the style's first road, building
  or label layer (the rule of section 6, `IsRoadBuildingOrLabel`). With no VectorTiles under it, it draws where it stands.

The name and meaning follow Mapbox Standard's middle slot, "Above land, water, and terrain but below roads, buildings,
and labels". The patch is a plain `Group (VectorTiles, Hillshade)`; the order stays the Group's; VectorTiles has no new
pin. `GlobeNode.GpuLayersOf` does the placing, held by
`HillshadeFacts.The_Middle_slot_goes_into_the_nearest_vector_style_under_it_and_Top_stays_where_it_stands`.
Help: `Terrain\HowTo Shade the relief under the roads` (Slot Middle, Blend Mode Multiply, the Peak in Hong Kong). It
was seen in vvvv by me: 0 errors, roads and labels sharp over the relief.

## 9. Six blend modes, Multiply2x by default (2026-12-19)

The maintainer, after the multisampling fix (NOTES 2026-12-19): Multiply "看起来好多了", asked for more modes, and for the
best-tested one as the default. What was called `Multiply` until then was 2 x src x dst (half grey neutral: shadows darken,
highlights brighten) - not the Multiply of Skia's `SKBlendMode` or ArcGIS, which only darken. So it was renamed.

| mode | result | GPU blend (colour; alpha kept) | PSMain gives |
|---|---|---|---|
| `Normal` | MapLibre's: painted over | One, InverseSourceAlpha | the shade, premultiplied |
| `Multiply` | dst x c, only darker | Zero, SourceColor | the shade over white |
| `Multiply2x` (default) | 2 x dst x c, Direct3D's MODULATE2X | DestinationColor, SourceColor | the shade over half grey |
| `Screen` | c + dst - c x dst, only lighter | One, InverseSourceColor | the shade over black |
| `Darken` | min(dst, c) | Min | the shade over white |
| `Lighten` | max(dst, c) | Max | the shade over black |

Names are Skia's where the mode is Skia's - a vvvv user knows them from VL.Skia. Normal and Multiply keep the values 0
and 1, as saved patches store the name. Overlay and Soft Light (QGIS, ArcGIS) need the colour under the layer inside the
shader - the hillshade drawn into a texture of its own first - and are not built.
