# The node surface, second round - 2026-12-17

The user, back at the package after the terrain work: a `GlobeWindow` with `VectorTiles` connected and
Enabled on showed nothing, and the help patches seemed to need GlobeWindow's first two pins set
("一般用户是很难做到这一点"); and `VectorTiles` reads as "OpenFreeMap's OSM tiles", not vector tiles in
general ("它并不等于 Victor-Tiles 本身"). Asked: survey how others do it, a round of node design, and the
lessons into the `vvvv-node-design` skill.

## 1. What was wrong in the first report - measured in vvvv 8.0

Three scratch copies of `Layers\HowTo Draw vector tiles`, Enabled on, opened with Shoot-Patch:

| variant | window | log |
|---|---|---|
| as shipped | Tokyo in Liberty | `107 layers drawn` |
| **no Style linked** | **one flat blue** | VectorTiles: `no Style`; Globe: `nothing to draw: connect OpenStreetMap, XyzTiles or another layer to Input` |
| GlobeWindow bare: no Bounds / Bound to Document, no GlobeCamera | the whole globe in Liberty, labels | `10 built` |

- **GlobeWindow's two Create pins are not needed.** They are SceneWindow's (`Bounds`, `Bound to Document`,
  Optional, defaults `1000, 40, 786, 432` and False, from RenderWindow in VL.Stride.Engine.vl). `Save Bounds`
  writes every move of the window back into the document, which is why every help patch holds a value; `Bound
  to Document` only decides whether closing the window closes the patch. vvvv's own help shows both on 80 of
  99 SceneWindows and 88 of 96 Skia Renderers - a help-patch habit, copied here (17 of 18 GlobeWindows).
- **The cause: `VectorTiles` with no `Style` draws nothing, silently.** `Style` defaults to null; the only
  word is its `Status` output, and the window's own Status points the wrong way (it counts raster layers).

## 2. How vvvv's packs say "something is missing"

- Content nodes with no content draw nothing (8 of 10 read: ImageReader, DrawImage, SVGReader, AudioPlayer
  ...); only text nodes carry placeholder content (`Text` = "[text]").
- Outputs carry it (`Success` 315, `Error Message` 48, `Status` 21 output pins in the 2026.8.0 packs) - and
  **the node itself carries a warning**: `NodeContext.AddPersistentMessage(MessageSeverity, string, bool
  includeAncestors)` (VL.Core 2026.8.0) returns an IDisposable; VL.Stride's components warn "should only be
  connected to one Entity", VL.CoreLib's channels warn on the node. `includeAncestors` shows it on the patched
  node that holds it too (a layer inside GlobeWindow).

## 3. How other libraries shape a vector tile layer (sources: the survey of 2026-12-17)

| shape | who | with no style |
|---|---|---|
| A. the style document is the entry, its sources inside it | MapLibre GL JS ("calling Map.setStyle is required to render the map"), ol-mapbox-style, Tangram (a scene file), ArcGIS given a style URL | nothing |
| B. a source (`{z}/{x}/{y}.pbf` template, TileJSON, PMTiles) + rules per source layer in code | OpenLayers (`VectorTileSource` + style), Leaflet.VectorGrid (`vectorTileLayerStyles` per layer), protomaps-leaflet (`paintRules`), deck.gl MVTLayer (accessors), Mapbox Unity (a visualizer per layer) | - |
| C. a source drawn in a **default style** until a style overrides it | ArcGIS JS ("rendered using a default style"), QGIS (Source URL and Style URL two fields of one connection; no style: one symbol per geometry type), Cesium for Unreal (`DefaultStyle`), OpenLayers (its built-in fill/stroke), VectorGrid (`L.Path` defaults), Mapbox Unity ("vector layers now come with default styles") | something, in plain colours |

VL.Globe today is shape A only. Free sources a user may bring: OpenFreeMap (keyless; styles liberty, bright,
positron; TileJSON `tiles.openfreemap.org/planet`, OpenMapTiles schema, maxzoom 14), OSMF's
vector.openstreetmap.org (Shortbread, a usage policy), VersaTiles (Shortbread; styles colorful, gray ...),
Protomaps (a PMTiles file; its hosted API needs a key), MapTiler (key).

## 4. Decided (the user, 2026-12-17)

- **VectorTiles = a source and an optional style** (shape C, as QGIS's two fields): `URL` takes a
  `{z}/{x}/{y}.pbf` template or a TileJSON; empty = the style's own source, or OpenFreeMap's planet when no style
  is connected. With no `Style` the tiles are drawn in plain colours from a `VectorStyle` (fills, lines, points of
  every source layer - OpenLayers', QGIS's, ArcGIS's default style); with one, MapLibre's full path, and a `URL`
  then replaces the style's vector source (a style applied to the user's own tiles of the same schema).
- **The link-breaking changes are done in this round too** ("一起做"), so VL.Globe and VL.Mapsui are one family
  again; the help patches are migrated by script.

## 5. The changes

Link-keeping (a saved patch keeps its links):
| node | change | rule |
|---|---|---|
| every process node that can fail | the error shown **on the node** as a warning (`NodeContext.AddPersistentMessage`, removed when it clears) as well as in `Error Message` | section 2: vvvv's own nodes warn on themselves |
| Graticule | + `Opacity`, `Name` | every layer: Opacity, Name, Enabled |
| Geometry, FeatureLayer | + `Opacity` | same |
| OpenStreetMap, XyzTiles | + `Name` | same |
| every layer and terrain node | + `Success`, `Error Message` (the source's last failure) | skill 6: the last two outputs |
| Globe / GlobeWindow | the "nothing to draw" message counts every layer, not raster layers only | an error that points the wrong way |

Link-breaking (asked once, answered "一起做"):
| node | before | after | rule |
|---|---|---|---|
| Globe, GlobeWindow, VectorTiles, TileCache | `Status` | `Success`, `Error Message` | skill 6 (VL.Mapsui since 12-09) |
| VectorTiles | `Style` only | `URL`, `Style`, `Vector Style`, `Name`, `Cache`, `Enabled` (Opacity: section 6) | section 4 |
| GlobeCamera | `Initial Longitude`, `Initial Latitude` | `Initial Center` (Coordinate; unconnected 0 E 20 N) | one Coordinate (12-12) |
| CenterOn, FlyTo | `Longitude`, `Latitude` | `Center` | same |
| ScreenToGlobe, Pick | out `Longitude`, `Latitude` | out `Coordinate` | same |
| GlobeToScreen, GroundHeight, GlobePositionComponent | `Longitude`, `Latitude` | `Coordinate` | same |
| GlobeViewInfo | out `Center Longitude`, `Center Latitude` | out `Center` | same |
| ToGlobe, ToGlobe (Coordinate), FromGlobe | two ToGlobe variants; FromGlobe out lon/lat | one `ToGlobe` (Coordinate, Height); FromGlobe out `Coordinate`, `Height` | same; a variant that differs only in this is gone |
| GlobeCamera, FlyTo, GlobeViewInfo | `Heading`, `Tilt`, `Max Tilt` in degrees | in cycles (0.25 = a quarter turn) | angles in cycles (12-12) |
| GlobeCamera | `Field Of View` 45 (degrees) | `Vertical Field Of View` 0.125 (cycles) | OrbitCamera's own name and unit (its default 0.14) |
| FlyTo | `Duration` 0 = "chosen by the distance, as MapLibre" | `Duration` 3 s, 0 jumps | the claim was wrong (MapLibre jumps on 0; VL.Mapsui fixed the same 12-14) |
| DragRotate | `Degrees Per Screen` 180 | `Turn Per Screen` 0.5 (cycles) | same |

The log's view hash stays MapLibre's (degrees): it is pasted into MapLibre pages.

## 6. Done, and what is left (2026-12-17)

- **VectorTiles alone draws.** With no Style it builds a plain style in memory: every source layer of the tiles
  (`"source-layer": "*"`, an extension of ours, read only by VectorBucket and VectorPicking) as fills, lines and
  points in VectorStyle's colours (default: paper fill, grey lines). URL empty = OpenFreeMap's planet (OpenMapTiles
  schema, keyless). URL is a `{z}/{x}/{y}` template or a TileJSON; with a Style connected it replaces the style's
  vector sources, so one style draws another server's tiles of the same schema.
- **Seen in vvvv 8.0** (scratch copies of the help, Enabled on): VectorTiles with no Style in Tokyo (fills and
  lines, "3 layers drawn"); the same with a bare GlobeWindow (no Bounds, no Bound to Document, no camera): the
  whole globe; a wrong URL: `style not loaded: ...` on the node's Error Message, the node outlined as a warning,
  a `Warning:` line in the log. Six migrated help patches opened with Enabled on: each draws, no error in the log.
- **Help patches migrated by a script anchored on pin ids** (18 files): each lon/lat pair became one pin fed by a
  `Coordinate` node (its X/Y take the old values or the old IOBoxes) or read by a `Split`; degrees in IOBoxes and
  pin values became cycles; Status became Error Message (same pin id, so its IOBox stayed linked) with Success
  before it. Two placements were tidied by hand; the user's own arrangement is otherwise unchanged.
- `Test-PatchedDefinitions.ps1` learnt that ILSpy prints a fraction constant as `1.0 / 6.0` (GlobeCamera's Max
  Tilt default, 60/360, inside GlobeWindow).
- **Not done: Opacity on VectorTiles.** Every pass of the GPU vector path (fills, lines, extrusions, symbols, the
  raster passes) reads its colours from the style; a layer-wide factor needs a constant in each shader path.
  Its own step, with a test per pass.
- **Decided the same day (the user): one default style for every VectorTiles, the OpenStreetMap look.** OSM's own
  website map (OpenStreetMap Carto) is raster; its vector counterpart in that look is OSM Liberty, so the default
  is OpenFreeMap's Liberty, embedded in `VL.Globe.dll` (`Engine\VectorTiles\Styles\liberty.json`, the help's copy).
  Order: a wired Style; else plain colours when a Vector Style is wired; else Liberty - on the URL's tiles too,
  until the first decoded tiles hold none of the layers Liberty reads (another schema, e.g. Shortbread), when it
  falls back to plain colours and says so in the log.
- **Superseded:** the plain style's look. Water is a polygon in OpenMapTiles, so with no background the sea is
  paper-coloured and the land shows the globe's Background colour (as QGIS draws a vector tile layer with no
  style: one colour per kind, no background). A background layer would hide every layer under VectorTiles.
