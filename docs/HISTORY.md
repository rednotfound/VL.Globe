# VL.Globe — how it got here

Moved verbatim from CLAUDE.md's "Start here" on 2026-11-24, where it had grown one session at a
time into the log below. Current state and next steps: docs/ROADMAP.md (and CLAUDE.md, kept
out of the repository since 2026-12-13).

## Up to 2026-11-23

1. Read **[docs/ROADMAP.md](docs/ROADMAP.md)** — planned by release: **0.1 = VL.Mapsui's basics on a smooth
   globe plus draped vector tiles, 0.2 = terrain** (the user's decisions). Items 1, 1b, 2 are done and
   judged; vectors are **draped** (item 3, decided 2026-11-21); Geometry/FeatureLayer/VectorStyle exist
   (item 4); **4b** is done — MapLibre's render tests run in `dotnet test` (48/48 supported pass; fetch
   the fixtures first with `tools\Fetch-MapLibreFixtures.ps1`). **4c** step 1 is done — the painter
   reads MVT (98/164 fixtures pass, 90 counted); step 2, the node `VectorTiles [Globe.Layers]`, is
   built and seen in vvvv; the user found the drape "不太行" and chose the GPU (ROADMAP **4d**,
   [docs/DESIGN-GPU-VECTOR.md](docs/DESIGN-GPU-VECTOR.md), its "As built" and "Next"): built and
   judged by the user the same night ("大方向完全没有问题", "我觉得还行"), 178 tests green.
   Since then: the long Updates found (a per-frame large-object-heap list), 3D buildings, a 28-byte
   vertex, MapLibre's render tests on the GPU path (97 pass offscreen in `dotnet test`).
   Then labels (ROADMAP **4e**): point text and collision ported from GL JS, 154 fixtures pass on the
   GPU path, seen in vvvv on Liberty; then labels along lines (158 fixtures, 150 non-vacuous).
   Then icons (milestone 4), steps 1-4: sprites, point icons, the icon shader, joint placement -
   252 fixtures pass, 243 non-vacuous. Then step 5, icon-text-fit and stretch zones, with circle
   layers (needed by its fixtures) - 304 pass, 295 non-vacuous.
   Then step 6, symbols on lines (shields upright at line anchors, icons along lines) - 311 pass,
   302 non-vacuous; one-way arrows seen in vvvv at Kyoto Station, shields not yet seen.
   Then symbols past the source's maxzoom (laid out at the overscaled zoom, as GL JS) - street
   names along every street at Kyoto Station in vvvv.
   Labels now placed as GL JS (every 300 ms while moving): 60 fps tilted while no tiles arrive.
   2026-11-22 afternoon (NOTES.md, the last entries): the one-off hitch was the atlases (fixed, seen
   gone); layers hidden at a tile's zoom no longer built (Kyoto z14 9.1 -> 6.7 MB); line labels no
   longer step while panning close (the eye counts as a move); lines collide by first/last glyph.
   Placement still spikes 17-50 ms while tiles load in vvvv.
   Then: the style is a node (`MapLibreStyle (URL)` / `(File)`, Maputnik named for editing, the
   user's decision); 4f built - the tilt limited by the zoom; the fog built and then turned off by
   the user ("我宁愿没有"); vector tiles kept at the camera's zoom to 5 eye heights, 3D buildings
   fading out before that (seen tilted over Tokyo: "视野里面相对比较满了"; 853 MB there, over budget).
   A reported view is drawn offscreen by `ViewProbe` (VLGLOBE_PROBE=1 VLGLOBE_VIEW=#...).
   Then label fades (2026-11-22 night): CrossTileSymbolIndex, the pauseable placement (2 ms a frame),
   300 ms fades - built and tested (260 green, fixtures unchanged at 311); the user saw every fade begin
   with a blink (the fade change taken before the step: fixed, not yet seen again); the buildings'
   fade-out turned off ("还是太怪了"); seen again: "没什么问题". The GPU harness now turns by the
   style's bearing: 326 fixtures pass, 317 non-vacuous (viewport-glyph labels were turned to the line).
   Then point symbols turned with the map (rotation-alignment map, not yet pitched with it): 329 pass,
   320 non-vacuous, 262 tests green.
   **Next: ROADMAP 4g, as smooth as GL JS (the user, 2026-11-22: "远远不如人家那么流畅，还是卡卡的") -
   step 2 built (bytes halved, misses not); step 4 found the cause - workers' garbage (gen0 pauses),
   the style expressions interpreted per feature. Built: expressions compiled once, decoded tiles as a
   few arrays, buffers made on the workers, off-screen line labels not walked, parameters set through
   accessors - bench misses 3-5% -> 0.0-0.1%, worst frame 19-20 ms (GL JS 0%, 17). Zoom bench (2026-11-23, dotnet-gcdump):
   features as rows of arrays, line labels as structs, value strings made at first read, each draw's values in one buffer -
   3.4% -> ~0.7% (GL JS 0.2-0.4%); the user: "好很多", then stopped 4g there (ROADMAP 4g, "Stopped here", lists what is left).
   ROADMAP 4h (the dark globe through styles past a source's maxzoom, docs/DESIGN-OVERSCALED.md):
   GL JS read - it is B; the user chose B': ground passes take the true sphere's depth, the far side
   cut along the ray. Built 2026-11-23 night, 315 green, offscreen probes now draw the globe tiles' depth.
   Seen by the user in vvvv: "似乎成功了"; zoom bench 0.1% missed (no cost). Then ROADMAP 6: the
   attribution drawn bottom right by every Globe (built 2026-11-23, seen by me, not yet by the user).
   Then Attribution pins on FeatureLayer/Geometry (the user's choice) and the poles filled GL JS's way
   (edge rows stretched to the pole; caps for a style's background), 334 green, seen by me in vvvv.
   Then the drag near the poles (flashed to the pole): GL JS's globe pan below MapLibre zoom 12, the
   grab above (`GlobeView.DragSession`), centre latitude within ±85.05 - 346 green, not yet seen in vvvv.
   Then the help patches reorganised as VL.Stride/Skia's (topics + subfolders: Overview, Layers, Camera,
   Input, Objects; point + model merged into Objects\HowTo Place objects on the globe), all 11 compile.
   Then F1 flags (tools/Set-HelpFlags.py, all 31 nodes) and cells for FeatureLayer, GlobeToScreen,
   ToGlobe (Coordinate), Group (Spectral). F1 tried by the user: works.
   The user arranged every help patch by hand (committed normalized, 6972235). Globe and GlobeWindow are
   Enabled by default since 2026-11-23 (as SceneWindow/Renderer; help toggles still OFF). Node design
   rules: the `vvvv-node-design` skill (~/.claude/skills). **NEXT: ScaleBar, ZoomButtons, Click
   (ROADMAP 6) when the user asks; VectorTiles' Enabled default is still to decide.**
   Then (2026-11-23) the node surface made vvvv's (docs/DESIGN-NODES.md): navigation nodes [Globe.Navigate], pins in vvvv's
   order, one Input + Group, GlobeCamera as OrbitCamera. Next: the user's judgement of the gestures and the help patches' layout.**
   Research: [docs/RESEARCH-0.1.md](docs/RESEARCH-0.1.md), [docs/RESEARCH-VECTOR.md](docs/RESEARCH-VECTOR.md).

## 2026-11-24 to 28 - towards the first release

- **11-24, an engineering pass**: the engine in eight folders, the tests mirroring them, probes skipped
  unless `VLGLOBE_PROBE=1`, the tools reading `tools\Nodes.psd1`; VectorTiles' drape retired; every raster
  layer a GPU layer (ROADMAP 6c), the globe a sphere in its Background colour. Light: `SunLight`, the wall's
  ambient occlusion, cast shadows in two cascades (docs/DESIGN-LIGHT.md).
- **11-25**: lines at the limb held a pixel wide, overlapping translucent buildings blended once, the view's
  size read at draw time; `Pick` (ROADMAP 6d).
- **11-28, the last session before the release**: Pick and the vertical drag judged by the user; a check
  for links dropped inside patched definitions (`tools\Test-PatchedDefinitions.ps1`); the help reorganised
  around vector tiles (an Explanation, `Example Tokyo in 3D` with a quieter Liberty, `Camera\HowTo Set where
  the camera starts`); README in the vvvv library shape; the shadows' baseline measured; a 160 ms frame in
  a pan removed (label opacities allocating); `TileCache` with Max Size, Max Age, Clear, and the default
  folders limited too - every feature run in vvvv from scratch variants of its help patch; the buildings'
  ground halo; the tools for iterating offscreen (`tools\Probe-View.ps1`, `..\vvvv-dev\tools`); a survey of
  Stride's effects and a prototype of screen-space ambient occlusion, left switched off (docs/DESIGN-EFFECTS.md):
  the user put GIS features before visual polish. Then the documents brought together and the release
  prepared: docs/RELEASE.md.

## 2026-11-28 to 12-13 - after the release: terrain, then vvvv 8.0

- **11-28, the release**: 0.1.0-alpha uploaded by the maintainer, installed back from nuget.org, tagged and a
  GitHub release made; the tree moved on to `0.1.1-alpha`. The terrain survey (docs/RESEARCH-TERRAIN.md)
  agreed the same day: Mapterhorn, one height function on the GPU for every pass, terrain an input of its own.
- **11-28/29, terrain step 1** (ROADMAP 0.2): DEM tiles, the atlas and `Elevation` in GlobeVector.sdsl, the
  opaque tiles displaced on the CPU, the floor above the ground; `Mapterhorn`, `XyzTerrain` and the `Terrain`
  pin. Walls from a mesh swap seen only in vvvv, fixed (NOTES 11-28, 11-29).
- **11-29, step 2**: vectors, labels, circles and buildings on the ground, judged by the user in San Francisco,
  Chongqing and Hong Kong; Hong Kong's flicker (coplanar faces, translucency) and its frame rate (17-30 fps,
  two causes fixed, the rest measured) in NOTES; Pick on the DEM early. Merged into `main` (7e26c25).
- **12-13, step 3**: the centre of the view on the ground (MapLibre's `centerClampedToGround`), ScreenToGlobe on
  the DEM with a `Height` output, `Height Reference` on GlobePositionComponent, `GroundHeight`; one entry for a
  globe with or without terrain (the user asked whether there are two systems: no, no terrain = ground at sea
  level). Tried with driven mouse input at the Matterhorn and in Hong Kong while the user was away. Merged and
  pushed (12fa223).
- **12-13, vvvv 8.0**: net10.0, VL 2026.8.0, Stride 4.3, as vl-mapsui and vl-nettopologysuite; one obsolete
  call replaced, no shader change; vvvvc 8.0's new dll name and the vvvv guard taught to the tools; 421 tests,
  every help patch opened in vvvv 8.0 with no error. Merged and pushed (9aa1d3e). 0.1.0-alpha stays the
  version for 7.4. Then CLAUDE.md taken out of the repository (git-ignored, kept locally), as in vl-mapsui and
  vl-nettopologysuite.

## 2026-12-17 - node round 2, a default style, a style editor

- **Node round 2** (docs/DESIGN-NODES-2.md): the user's VectorTiles drew nothing with no style and every signal
  pointed elsewhere (NOTES 12-17). VectorTiles became URL + optional Style and draws alone; errors show on the node
  and as Success / Error Message; one Coordinate per place, angles in cycles, as VL.Mapsui; 18 help patches
  migrated by script. Merged into `main` (926ee27).
- **One default style** (the user: "OpenStreetMap's default style"): OSM's own map is raster, so OpenFreeMap's
  Liberty, the vector OSM look, is embedded; tiles of another schema fall back to plain colours (d732f5b).
- **The style editor** - the user asked to port Maputnik into the editor. Said plainly that a rebuild would take
  months; agreed instead (docs/DESIGN-STYLE-EDITOR.md): step 1 `SetLayerVisible/Color/Width/Opacity` by layer id
  and `MapLibreStyle (Default)` (811dd48); the user then asked whether an editor still needs those nodes - no:
  step 2 the Style Editor window (Ctrl+Shift+M, `VL.Globe.HDE.vl`) writes the style file of the selected
  `MapLibreStyle (File)`, the file Maputnik opens; the Set... nodes stay for changes while a patch runs (e6ca8ad).
  Seen in vvvv with posted clicks; the shortcut and the help patches are still the user's to look at.
  All merged into `main` locally, not pushed.

## 2026-12-18 to 19 - hillshade blends, then terrain bugs in Hong Kong and a review

- **Hillshade** got the blend modes the user asked for (Normal, Multiply, Multiply2x, Screen, Darken, Lighten;
  Multiply2x by default), its help patches arranged by the user (docs/DESIGN-HILLSHADE.md).
- **Labels on terrain** (NOTES 12-19): the Peak's names looked under the ground. Twice the cause was claimed from CPU
  "data" that could not fail; the user insisted ("我很明确他们看起来的位置在地表之下"). Found by the shader's own
  readback: fxc's `asin`/`atan2` put the height lookup ~260 m off, labels ~100 m inside the ridge. Fixed without
  inverse trig (`WorldOf`); text mixed in sRGB; labels behind a hill fade (the user's choice: GL JS's way). The lesson
  went into the vvvv-node-design skill (section 8a) at the user's request.
- **Buildings** (NOTES 12-19): columns hundreds of metres high near Repulse Bay - a multipolygon's centroid up the
  hill; the user asked why roofs followed the slope - fixed as Mapbox's flat roof.
- **The review** (docs/REVIEW-TERRAIN.md): every place we differ from GL JS / Mapbox, which the host forces (one), a
  correction about the drape, and experiments before a refactor - the user: "我们下来还是严谨一些".
  Committed on `main` (53695e0), not pushed.
- **12-21, 0.2.0-alpha prepared**: the light became nodes in Environment (DirectionalLight, GlobeLight, a default light for buildings and models), then the release gate. Test-Install caught an apostrophe in a help file name that broke the installed patch's compile; renamed, and the package check now refuses such names.
- **12-21, the user's look at the help**, one patch at a time: the Style Editor example was not understood ("如果是一个
  style editor，那么我们肯定要有一个 style editor 在这个界面里面") - the editor became the node `StyleEditor` (Path,
  Open Editor, Read -> Output; Ctrl+Shift+M removed; DESIGN-STYLE-EDITOR step 4). Mapterhorn turned yellow at start:
  a 404 for a tile the server lacks was counted as a failure (fixed). GSI's credit 国土地理院 drew as boxes in the
  attribution line: the line now falls back to a system font per character. The user tidied three Layers helps and
  added Hillshade to the GSI help.
- **12-21, 0.2.0-alpha published**: merged and pushed (fe5cb6f), uploaded by the user, installed back from nuget.org
  (signed, every help patch compiled), tag and GitHub release; the tree moved on to `0.2.1-alpha` (837c746, pushed).
  490 tests, 24 help patches.
