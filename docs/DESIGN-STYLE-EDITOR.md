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
| 2 | The Style Editor window (Ctrl+Shift+M): the layers of the selected `MapLibreStyle (File)`'s file, with show/hide, colour, width and opacity, written to the file | built 2026-12-17 |
| 3 | Everything else (expressions, text, icons, filters) stays in Maputnik, then `Read` | exists |
| 4 | The editor as a node: `StyleEditor` (Path, Open Editor, Read -> Output); Ctrl+Shift+M and the selection of a `MapLibreStyle (File)` removed | built 2026-12-21 |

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

**Seen in vvvv** (2026-12-17, Tokyo at 2500 m, `help\VL.Globe\Layers\HowTo Change the layers of a style.vl`):

- With the four edits on: no buildings, coral water, translucent labels.
- With the ids emptied: Liberty as it is.
- With a wrong id: `no layer 'nosuch' in the style` on the node, which is outlined as a warning.

Tests: `test\VL.Globe.Tests\VectorTiles\StyleEditFacts.cs`.

## Step 2: the Style Editor window

**Where the changes are kept: the style file, not the patch.** The plan at first said the window would write
its changes "to these nodes or to the style file". The user asked whether all those nodes were still needed
once there was an editor, and they are not. A window that adds a Set... node per change would leave the patch
a long chain of them. So the decisions are:

- **The window writes the `.json` file.** `MapLibreStyle (File)` reads it, and the patch keeps two nodes
  however much is changed.
- **The file is the one Maputnik opens.** It can go back and forth between the two editors, and onto a
  MapLibre web page.
- **The Set... nodes stay** for what a file cannot do: changes while the patch runs (a button, an
  animation, data). The help patch "Change the layers of a style" now says so.

**The shape.** It is VL.NetTopologySuite's GeometryEditor again:

- **`VL.Globe.HDE.vl`**, the editor-only document beside the package document, holds an `Application`.
  `Command` ("Style Editor", Ctrl+Shift+M) feeds `WindowFactory`, which opens a `SkiaWindow` whose input is
  the hidden node `StyleEditorWindow`. Ctrl+Shift+M is free in the Gray Book's shortcut list.
  `build.ps1` stages the document, evicts its `VL.Globe_HDE_Plugin` cache, and the nuspec ships it.
- **Which node the window edits.** It edits the `MapLibreStyle (File)` selected in the patch. The node knows
  its `UniqueId` from its `NodeContext`, and a static list pairs the two, as with GeometryEditor. With none
  selected, the window keeps the node it showed last, else takes the one made last.
- **`StyleFileSession`** is the model, with no Skia. It reads the file and applies the same edits as the
  Set... nodes (`StyleEdits.ApplyTo`). It writes indented JSON with non-ASCII left readable, through a
  temporary file. It keeps undo and redo as whole documents, and takes a file saved elsewhere as it is,
  starting the history again.
- **After every write the node is asked to read the file again** (`RequestRead`, the Read pin pressed by
  the window).
- **No blank frames.** VectorTiles now keeps the old style on screen until the new one has loaded, for any
  change of style. Each reload took about 0.5 s in vvvv.
- **A file that does not exist yet** can be made from the default style (Liberty), with a button in the
  window. That is how the built-in style is edited.
- **The window, `StyleEditorLayer`:**
  - the layers on the left, with a visible box, a colour swatch, the id and the type; typing filters them;
  - the selected layer on the right, with Visible, Colour (a saturation/value square, a hue bar and an
    alpha bar), Width and Opacity;
  - a drag is written when the mouse is released, so one release is one undo step;
  - a value the style sets by zoom or by data shows as "by zoom", and a pick replaces it.

**Seen in vvvv** (2026-12-17, a scratch patch, Tokyo at 2500 m, clicks posted to the window, the mouse not
used):

- **No file yet:** the window showed "the file does not exist" and its button. Pressing it wrote the file,
  99 layers.
- **Filter:** typing "water" left 6 of 99 layers.
- **Recolour:** selecting `water` and dragging hue, then saturation and value, made `#ef2318`. The globe
  drew red water.
- **Undo:** two Undo clicks gave blue water again.
- **The extension:** the log said `Starting VL.Globe.HDE` with no error.
- **Not tried:** the Ctrl+Shift+M shortcut itself needs a real keyboard, and is the user's to try.

Tests: `test\VL.Globe.Tests\VectorTiles\StyleEditorFacts.cs`. The window is drawn offscreen there to
`%TEMP%\vlglobe-style-editor.png`.

## Step 4: the editor is a node (2026-12-21)

The user, at the first look in vvvv: the help patch "Edit a style in the Style Editor" could not be read.
"如果是一个 style editor，那么我们肯定要有一个 style editor 在这个界面里面，或者说节点名字就叫做 style editor".
The patch held only `MapLibreStyle (File)` and an empty Path; the window, behind Ctrl+Shift+M, said
"The selected MapLibreStyle has no file on Path". Three faults, all of step 2's design:

1. **Not findable.** Nothing in a patch named the editor. In vvvv a window is a node in the patch (Skia's
   Renderer, Stride's SceneWindow); a shortcut that acts on the selection is how the editor's own tools work.
2. **An error before the first step.** With no file the window had nothing to show.
3. **The reader was also the editor's target**, a hidden effect on a node whose job is to read.

**What replaced it.** `StyleEditor [Globe.Styles]`: `Path`, `Open Editor`, `Read` -> `Output`, a MapLibreStyle for
VectorTiles' Style.
- `Open Editor` (rising edge, a Bang in the help) opens the window on this node. It reaches VL.Globe.HDE.vl through
  the hidden `StyleEditorRequests` node, an observable that replaces the menu Command; a press made before the
  extension listens is replayed to it.
- No file at Path: the default style (Liberty), drawn at once. The window shows its layers too, and the first change
  writes the file. With no Path (or an empty Path IOBox, which is a folder) the changes go to a scratch file of the
  node's own under `%TEMP%\VL.Globe\StyleEditor`, and the window says "not saved". When a Path is given and its file
  does not exist, the scratch file is copied there.
- A file that is there and is not a style is shown as the problem and never overwritten.
- `MapLibreStyle (File)` is a plain reader again: no registry, no Read pressed from outside.

**What it costs.** The window still opens only in vvvv's editor, not in an exported program. A WinForms window of
our own would need the package built for net10.0-windows (VL.Skia's SkiaRenderer is in its windows build only); a
style is decided while patching, so that was not worth it.

**Checked.** StyleEditorFacts: the default until a change, the scratch file, a Path given later, a folder as Path,
one request per press, the window taking the requested node. In vvvv: the help with Open Editor pressed on the
first frame opened the window docked beside the patch, titled "Style Editor · not saved", 99 layers, 0 errors.
