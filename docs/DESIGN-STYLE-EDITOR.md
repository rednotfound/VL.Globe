# A style editor for VL.Globe

Started 2026-12-17. The user asked for Maputnik inside the editor, so that a style can be written or changed
from a UI. The answer given, and agreed by the user the same day:

- **Rebuilding Maputnik inside vvvv is not the plan.** Maputnik is a large React application with its own
  MapLibre preview. Rewriting it would take months and would never catch up with the original. It also goes
  against the user's own order: GIS before visual polish.
- **The editor is built from small parts, and Maputnik stays.** The parts cover the most common edits.
  Anything more goes to Maputnik, with this loop:
  1. Edit the style in Maputnik and save it.
  2. Press `Read` on `MapLibreStyle (File)`.

  That loop exists since 2026-11-21. No automatic reload was asked for: `Read` is enough (the user).

## The steps

| step | what | state |
|---|---|---|
| 1 | Nodes that change a style's layers by id: `SetLayerVisible`, `SetLayerColor`, `SetLayerWidth`, `SetLayerOpacity`, plus `MapLibreStyle (Default)` to start from the built-in style | built 2026-12-17 |
| 2 | A window in the editor that lists the style's layers, with show/hide, colour and width. What it changes is written back to these nodes or to the style file | next |
| 3 | Everything else (expressions, text, icons, filters) stays in Maputnik, then `Read` | exists |

## Step 1: the Set... nodes

**What a layer id is.** It is the name of one entry in the style's `layers` list, for example `water`,
`road_minor` or `building`. A layer id is not a single feature on the map. Changing `road_minor` changes
every minor road. Changing one feature (one building red) is a different tool: a filter or a
data-driven property. That is left for later.

**The model.** These nodes are MapLibre GL JS's `setLayoutProperty('visibility')` and `setPaintProperty`,
made into values.

- **The edit list.** A `MapLibreStyle` carries a list of edits. Each Set... node returns a new
  `MapLibreStyle` with one more edit, and its input is left unchanged.
- **Where the edits are applied.** `VectorTileService` applies them to the style's JSON, after the
  source override and before parsing. No Set... node fetches anything.
- **The shape.** One node per property, so a value always applies and nothing needs an "unset" pin.
  The nodes are chained like Skia's paint nodes:
  `MapLibreStyle -> SetLayerVisible -> SetLayerColor -> ... -> VectorTiles`.
- **`Layer ID` patterns.** `Layer ID` is an exact id, or a prefix ending in `*`. For example, `road_*`
  matches every road layer, and `*` matches all of them.
- **The property each node sets, by layer type:**
  - Colour sets `fill-color`, `line-color`, `circle-color`, `fill-extrusion-color`, `text-color` or
    `background-color`.
  - Width sets `line-width`, on line layers only.
  - Opacity sets the type's opacity. For symbols it sets both text and icons.
  - Visible sets `layout.visibility`.
- **What an edit cannot do is shown on its node.** Examples: no such layer, or a width on a fill. The
  problem is written back into the edit, then shown as a warning on the node and as `Success` /
  `Error Message`. If an edit matched several layers and only some of them took it, that is not an error:
  `road_*` includes a fill layer and still widens the lines.
- **Identity.** These are process nodes, so they return the same object while nothing changes. A new
  object makes VectorTiles reload the style, because VL's change detection is identity.
- **No blank frames.** A changed value must not blank the map. VectorTiles keeps drawing the old style
  until the changed one has loaded. A style changed by Set... nodes is not fetched again: the JSON
  already fetched is reused. The test for "the same style" is that both come from the same reader
  value (`MapLibreStyle.Read`). Pressing Read again therefore still reads the file again.

### The review (vvvv-node-design section 0)

| node | inputs | outputs | notes |
|---|---|---|---|
| `MapLibreStyle (Default)` | none | Output | the style VectorTiles draws when Style is unconnected |
| `SetLayerVisible` | Input, Layer ID, Visible | Output, Success, Error Message | Visible defaults to true |
| `SetLayerColor` | Input, Layer ID, Color | Output, Success, Error Message | unconnected Color is red, so a dropped node shows |
| `SetLayerWidth` | Input, Layer ID, Width | Output, Success, Error Message | width in pixels, the same at every zoom |
| `SetLayerOpacity` | Input, Layer ID, Opacity | Output, Success, Error Message | opacity from 0 to 1 |

- **No `Enabled` pin.** These nodes fetch nothing. They are operations on a value, like Skia's
  `SetTextSize`. To switch an edit off, leave `Layer ID` empty: the style passes through unchanged.
- **Hidden effects** (section 1a): none. The nodes change only the value they return. VectorTiles owns
  the loading, and nothing else reads a `MapLibreStyle`.
- **Existing links:** none are broken. The nodes are new, and `MapLibreStyle` gained internal members
  only.
- **A known limit.** A value replaces the style's own value, including a zoom-dependent one. For example,
  Liberty's roads widen with the zoom, and a constant from `SetLayerWidth` replaces that.

**Seen in vvvv** (2026-12-17, Tokyo at 2500 m, `help\VL.Globe\Layers\HowTo Change a style's layers.vl`):

- With the four edits on: no buildings, coral water, translucent labels.
- With the ids emptied: Liberty as it is.
- With a wrong id: `no layer 'nosuch' in the style` on the node, which is outlined as a warning.

Tests: `test\VL.Globe.Tests\VectorTiles\StyleEditFacts.cs`.
