# Terrain review — where VL.Globe differs from GL JS, and the experiments before a refactor (2026-12-19)

Written at the user's request after a day of terrain bugs in Hong Kong ("我们下来还是严谨一些"): record every
finding first, then experiment, test each experiment on its own, decide the final approach with the user, and only
then refactor. Nothing here is decided yet except what section 1 lists as done.

## 1. What 2026-12-19 found and fixed (details in NOTES.md, same date)

| # | seen by the user | cause | fix | held by |
|---|---|---|---|---|
| 1 | labels at the Peak "under the ground" | (a) text over its halo mixed in linear light, pale; (b) the label's height read ~260 m away: fxc compiles `asin`/`atan2` to ~1e-4 rad approximations | (a) `OverInSrgb`; (b) `WorldOf`: latitude by Mercator's log, longitude as a small angle from a per-tile reference given in double by the CPU | `LabelElevationFacts` (a regex that fails on the old shaders) |
| 2 | — (asked for) | labels behind a hill stayed visible | labels fade where the terrain hides them, as GL JS's `calculate_visibility`, tested 30 m + 1 % of the distance above the anchor | probe views, vvvv |
| 3 | buildings shooting up hundreds of metres, Repulse Bay | the centroid was the multipolygon FEATURE's: OpenMapTiles merges buildings of one height across a tile | one centroid per polygon (closing point not counted twice, as GL JS) | `EachBuildingOfAMultipolygonStandsOnItsOwnCentroid` (fails on the old builder) |
| 4 | "a roof should be flat, not follow the ground" | roof = max(ground under, ground at centroid) + height: uphill corners rose with the slope | Mapbox GL JS's height alignment "flat": `max(c_ele + height, ele + base + 2.0)` | probe views, vvvv (the user: "似乎修了") |

After the fix, Hong Kong Island's 35 z14 tiles: 20 of 1,149,314 building vertices still have their way to the centroid
clamped (buildings over ~300 m across); before it, 6180 of 12351 in one tile.

## 2. Where we differ — and whether the host forces it

Sources: the repo's own records (RESEARCH-TERRAIN, DESIGN-*, NOTES, code comments), gathered 2026-12-19. **Verified**
= the reference's source or docs were read and quoted; **repo** = stated in our docs, not re-read today;
**unverified** = nobody has read it.

| # | topic | GL JS / Mapbox | ours | why ours | forced by vvvv / Stride? | risk on terrain |
|---|---|---|---|---|---|---|
| D1 | fills and lines on terrain | render-to-texture per terrain tile (1024²), draped (repo: RESEARCH-TERRAIN §2) | real geometry, each vertex raised (algorithm B) | **a mis-citation**, see section 3 | **no** - Stride renders to textures | everything between two vertices floats or is buried; the root of D2 |
| D2 | how finely fills and lines are cut | MapLibre `subdivision.ts` along a grid; Mapbox elevated lines every EXTENT/64 (repo) | every edge longer than 1/64 of the vector tile (`TerrainCells = 64`): ~38 m at z14 data; street-level ground cells are metres; fill triangles split by their longest edge, not along the mesh | Mapbox's number taken over, not measured | **no** - a desktop GPU takes 10x the vertices; the cost is worker garbage (11-29: 24x the vertices when cut per cell) | roads buried under ridges, floating over valleys (the Peak Tram band was not this: section 7) |
| D3 | building foot | MapLibre: the whole polygon raised by the centroid's elevation (verified: its bucket's comment "The renderer raises the whole polygon by the elevation at this point"); "10 m basement" (repo, unverified); Mapbox: `h_base = ele + (base == 0.0 ? -5.0 : base)` (verified) | each corner on the ground under it, 2 m into it; **walls are not cut** (`_maxSegment => _extruding ? _sphereSegment`), so a long wall's foot is straight between corners | 2 m: no record | no | a rise between two corners covers the foot; a dip shows a gap under the wall (perhaps the dark wedge of the user's view 1) |
| D4 | ground layers' depth | each 2D layer a fixed depth range, no real depth compared (repo: DESIGN-OVERSCALED) | the real depth kept, pulled toward the eye (`0.75*depthSpan`, `GvLift`) | the map shares a Stride scene with the user's entities | **yes** - vvvv's use case; and the transparent stage's depth is read-only in vvvv, so buildings and label occlusion work on copies of it | any height mismatch shows as streaks or missing coverage (the 12-19 multisampled streaks) |
| D5 | the way to a building's centroid | the centroid itself in a vertex attribute (Mapbox `a_centroid_pos`, verified) | two signed bytes, 1/1024 tile, ±0.124 tile (~300 m at z14) | the 28-byte vertex | no - 4 more bytes | 20 vertices on the island (the largest buildings); also ±1 m of rounding per vertex: a roof flat to ~0.5 m on steep ground |
| D6 | a building cut by a tile edge | MapLibre: centroid from the tile's own geometry (verified, bucket); Mapbox v3: matches the halves across borders (**unverified**, the subagent's belief) | one centroid a tile | not done | no | a step in the roof at the tile edge on a slope |
| D7 | buildings united, covered walls dropped | no such step (repo) | translucent buildings of one height united (Merge.cs), a wall another covers dropped (Walls.cs) | measured flicker in Hong Kong, 11-29 | no | a podium and its tower have two centroids: on a slope a dropped wall leaves a gap |
| D8 | DEM density | 128 grid on 512 px, DEM one level coarser (repo) | 64 grid, DEM at L-2; vector tiles read a table of up to 64x64 cells | argued equal on paper | no | coarse tables sank roads (fixed 12-19) |
| D9 | label occlusion, label colour | `calculate_visibility`; text mixed in sRGB values | lifted 30 m + 1 %; `OverInSrgb` | measured 12-19 | no | names fade wrongly near crests |
| D10 | hillshade DEM | its own raster-dem tile | terrain's DEM, 4x coarser | prototype | no | softer only |
| D11 | shadows | — | buildings outside the camera's tiles cast none; the ground casts none | cost | no | shadows missing at the view's edge |
| D12 | camera, GlobeToScreen | MapLibre does not go to street level on a globe (repo) | floor from the ground under the eye only; GlobeToScreen hides behind the sphere only | step 3 | no | eye ~50 m from a cliff; entities drawn through hills |

**What the host does force:** D4 (a shared scene and a read-only transparent depth). Not forced but host-specific:
fxc's approximate `asin`/`atan2` (Chrome's WebGL on Windows goes through ANGLE to D3D and the same compiler: GL JS is
safe because it never computes longitude in a shader); SDSL's quirks (fxc stack overflows on some branches, PSMain
cannot `return`) shape the code, not the algorithms. **What the desktop allows** that GL JS's mobile budget does not:
more vertices, more bytes a vertex, MSAA - so GL JS's economies (drape, coarse cuts) need not be copied for their
cost alone.

## 3. A correction: the drape was never rejected as GL JS does it

RESEARCH-TERRAIN (2026-11-28) set aside option C, "render-to-texture drape (MapLibre, Mapbox)", partly because "it is
the drape the user judged 不太行 on 11-24". What the user judged on 11-21/24 (ROADMAP 4c, ARCHITECTURE 5b) was a
**SkiaSharp painter on the CPU** drawing vector tiles into the tile images: every new view re-drawn by the CPU, a
line's width baked at one zoom. GL JS's drape is the GPU drawing the geometry into a texture per terrain tile each time
it changes. The user's reason (pixels cached instead of geometry) does not apply to it as such. Option C's real costs
are the ones RESEARCH-TERRAIN also lists: lines blur in near, pitched tiles; a re-render budget a frame; memory. It has
to be weighed again, by experiment, against a finer cut (D2).

## 4. The plan: experiments, each tested on its own, then a decision, then the refactor

Order agreed 2026-12-19. Each experiment on a branch of its own, behind a switch, measured against the same baseline
build; none merged before the decision.

**E0 — the tool first.** `Probe-View.ps1` puts the eye at the hash's height above sea level: at the Peak (ground
~400 m) the eye was inside the hill and view 1 drew black. Lift the eye by the ground under it, as the camera nodes do
(`GlobeView.SettleOnGround`), so every reported view can be drawn offscreen.
*Done 2026-12-20:* the probe already lifted the eye; what failed was the DEM - a 404 never led to its parent being
asked, so the Peak stood on zoom 2's heights (NOTES 2026-12-20). Fixed in the engine (`TerrainTiles.Available`), which
vvvv shares: a street-level view looking down in Hong Kong had the same fault.

**E1 — geometry, cut along the ground.** Cut fills and lines where the ground mesh's cells are cut, at the shown globe
tile's level (MapLibre's subdivision: read `subdivision.ts` first and quote it), walls too (D3). Measure vertices,
MB, build ms a tile, GC pauses (`Globe perf` lines), and the height mismatch (below).

**E2 — GPU drape.** Fills and lines (not symbols, not extrusions) drawn into a texture per shown globe tile, as GL JS
(read its `render_to_texture.ts` / `terrain.ts` first); the texture sampled by the ground mesh. Measure the same, plus
sharpness of lines in pitched near views and the re-render cost when panning.

**E3 — buildings.** Read MapLibre's fill_extrusion shader (the path tried, `src/shaders/fill_extrusion.vertex.glsl`,
was 404 - find it) and Mapbox's for the basement and wall cutting; the centroid as 4 bytes of its own (D5); a tile-edge
building's halves (D6: read Mapbox v3's border handling before claiming it); the podium/tower gap (D7).

**Independent testing** (each experiment alone, against the baseline):
- the views: the user's three of 12-19 (logged in NOTES), the Peak Tram band, Mid-Levels, the Matterhorn, Chongqing,
  San Francisco's hills;
- **heights from the GPU, not a CPU copy** (12-19's lesson, vvvv-node-design skill 8a): a readback of each ground
  layer's height minus the mesh's under it, per pixel - counts of pixels buried / floating by more than 0.5, 2, 10 m;
- pixels against the baseline (`Compare-Captures.ps1`), and frame time (`GpuTimer`), build ms, MB, GC pause;
- a second agent reviews each experiment from its code and numbers, not from my conclusion;
- then the user in vvvv, one look per experiment.

**Decision** with the user from the table of numbers; **then the refactor**, in safe steps (the user's rule: one
architecture over special cases), each step with its test.

## 5. What the references were found to do (read 2026-12-20, maplibre-gl-js main)

- **MapLibre never cuts geometry for terrain.** `src/render/subdivision.ts`: "Only globe uses subdivision
  (`granularity >= 2`), so mercator is never affected" - it cuts for the sphere's curvature. Its granularity
  (`vertical_perspective_projection.ts`): fill `SubdivisionGranularityExpression(128, 2)`, line `(512, 0)`, halved
  each zoom: at z14 a fill is cut in halves and a line not at all. E1's premise ("MapLibre's subdivision, along the
  ground") was wrong: E1 has no reference; it is our own path, measured against the drape.
- **On terrain MapLibre drapes** (`src/webgl/render_to_texture.ts`): `LAYERS_TO_TEXTURES` = background, fill, line,
  raster, hillshade, color-relief, drawn into a texture per terrain tile and mipmapped (`obj.texture.generateMipmap()`),
  re-rendered when a source tile or the zoom under it changes - "one tile per frame once it has stopped, nearest to
  the camera first". Size: `rttSize = terrain.tileManager.tileSize * qualityFactor`; terrain tiles are
  `source.tileSize * 2 ** deltaZoom` (512 x 2 = 1024, `terrain_tile_manager.ts`) and `qualityFactor = 2`
  (`terrain.ts`) - 2048 px a terrain tile.
- **MapLibre's buildings on terrain** (`src/shaders/glsl/fill_extrusion.vertex.glsl`): `height_terrain3d_offset =
  get_elevation(a_centroid)`; `base_terrain3d_offset = height_terrain3d_offset - (base > 0.0 ? 0.0 : 10.0)` -
  foot and roof both on the centroid's ground, the foot 10 m into it ("a basement"); `a_centroid` a vertex
  attribute of its own. Walls are not cut. (Mapbox, read 12-19: `h_base = ele + (base == 0.0 ? -5.0 : base)`, the
  foot on each corner's own ground; ours is Mapbox's with 2 m.)

## 6. E1, measured (2026-12-20): a finer cut is not the lever

**The measure** (`Probe-View.ps1 -Set @{VLGLOBE_TERRAIN='1'; VLGLOBE_HEIGHTS='2'}`, `GpuFixtureRenderer.MeasureHeightsFromAbove`):
the frame built for the user's view, drawn again by an orthographic camera straight above the view's centre (a square
`VLGLOBE_HEIGHTS_SIDE` metres wide, 4096 px); the ground layers write their own depth (`VectorRenderer.GroundDepth`, test
only), the ground mesh its depth, and the difference per pixel is the height between them - the GPU's heights, no CPU
copy. Floating is read on the nearest layer at a pixel, buried on the farthest (overlapping layers hide neither); the
ground pass's pull towards the eye (0.75 of a pixel's depth span) is undone per pixel. Each version of the measure was
checked against a coarse cut (`VLGLOBE_TERRAIN_CELLS=16`), which it must count as worse: at the Peak fills buried > 2 m
0.2 % -> 21.6 %.

Two earlier versions were wrong and are kept only as switches: along the view's own rays (`VLGLOBE_HEIGHTS=1`) a road
behind a ridge fails the same depth test as a buried one - the first table counted the roads behind Victoria Peak as
"buried > 10 m"; bounding it to 50 m of the visible ground did not help near the horizon.

**Today's cut (64 a vector tile), straight above, share of pixels off the ground mesh by more than 2 m (buried / floating):**

| view | square | fills | lines |
|---|---|---|---|
| the Peak `#18.72/22.26837/114.16993/157.1/27.1` | 0.5 km | 0.2 / 0.0 % | 0.0 / 0.0 % |
| Repulse Bay (the user, 12-19) `#17.59/22.25824/114.19134/-74.8/60.0` | 4 km | 0.1 / 0.0 % | 0.0 / 0.0 % |
| Kowloon side (the user, 12-19) `#16.31/22.30407/114.18322/-2.7/60.0` | 4 km | 0.0 / 0.0 % | 0.0 / 0.0 % |
| Peak Tram `#15.70/22.27110/114.15455/-21.4/59.4` | 5 km | 0.1 / 0.0 % | 0.3 / 0.0 % |
| Matterhorn `#14.50/45.98000/7.66000/-30.0/60.0` | 16 km | 1.2 / 1.1 % | 3.0 / 7.3 % |
| Chongqing `#16.00/29.56000/106.57000/0.0/60.0` | 4 km | 0.0 / 0.0 % | 0.1 / 0.0 % |
| Twin Peaks `#16.50/37.75440/-122.44770/0.0/60.0` | 4 km | 0.2 / 0.1 % | 0.1 / 0.0 % |

More than 10 m: at most 0.1 % anywhere. A finer cut changes little and costs much: at the Matterhorn 64 -> 256 cells
took lines from 3.0 / 7.3 % to 1.8 / 5.9 % and the GPU vectors from 108 to 505 MB; in Hong Kong (Repulse Bay, along the
view's rays) 181 -> 491 MB for no change. **E1 as a cut density is set aside.** Where the error is left - the Alps, where
Mapterhorn has metre data - the lines' heights come from the vector tile's DEM table (D8), which a cut does not change:
a candidate of its own, not measured yet. What the user saw in Hong Kong (the Peak Tram band, roads "under ridges") is
not explained by heights off the ground: within 2 m for 99.7 % of road pixels there - look at it in the picture next.

A transient: one batch run of the Peak built no vector tiles in 293 s (0 px); two reruns gave identical numbers.

## 7. The Peak Tram's band: a hole from the 404 bug, not a line (2026-12-20)

The band the user saw on 12-19 at `#15.70/22.27110/114.15455/-21.4/59.4` was drawn again offscreen with the code
before E0 (2edc0b0): every pixel of it is the clear colour, 11167 px - nothing drawn there at all. It crosses the
hillside, not along the tram. The near tiles stood on zoom 2's heights (no ancestor of their 404'd DEM was asked),
the far ones on z12's; the step between them was deeper than the skirt. With E0 (c198d56) the same view has none
(6 single pixels, on text of the same grey). So D2's guess in section 2 ("likely the Peak Tram's black band") was
wrong, and the band is closed by E0. What is left is a moment: until a 404 has climbed to a tile that answers (one
level a round trip, as MapLibre's `_updateRetainedTiles`), near tiles stand on a coarser loaded ancestor, and the step
can show briefly. Unmeasured; NOTES 2026-12-20.

**Seen by the user in vvvv 2026-12-21** (`Example Hong Kong in 3D`, built from 75da4ca: the 404 fix and the 10 m foot): "黑带好像没有了" - the band is gone.

## 8. E3, first measures: the foot of a wall, the tile edge, the stripes (2026-12-20)

**The foot (D3).** A switch on the branch (`VLGLOBE_BASEMENT`, the metres a base-0 building's foot goes into the
ground, today 2) drew six views with terrain at 2, 10 (MapLibre's basement, `fill_extrusion.vertex.glsl`:
`base_terrain3d_offset = height_terrain3d_offset - (base > 0.0 ? 0.0 : 10.0)`) and 50 m, each against 2 m; 2 against
2 differed by 0 px, so the drawing is repeatable. Pixels changed by more than 12 (sum of RGB), 10 m against 2 m:

| view | changed | of which by more than 100 (ground -> wall: a gap closed) |
|---|---|---|
| Mid-Levels `#17.20/22.27900/114.15200/-21.4/60` | 0.46 % | 9 px |
| the Peak | 0.05 % | 2 px |
| Repulse Bay | 0.90 % | 75 px |
| Kowloon side | 0.73 % | 61 px |
| Chongqing | 1.63 % | 442 px (0.04 %) |
| Twin Peaks | 2.31 % | 83 px |

50 m changes almost nothing more than 10 m. The changed pixels line every wall's foot, 10 m lighter than 2 m by ~10
of 255: the wall's vertical gradient runs from its foot vertex to its top, so a deeper foot lightens the visible
bottom. MapLibre's does the same (its gradient by `t`, the vertex's top/bottom, over `gradient_base`/`gradient_height`
taken before the terrain offset). Real gaps under walls - large changes - are at most 0.04 % of the picture: small
slivers at the foot of a few buildings on Chongqing's slopes. **Finding: the foot is not a visible problem; 10 m
as MapLibre closes the slivers at no cost (one constant) and matches its shading at the foot.**

**The tile edge (D6).** MapLibre drops walls along the clip lines out in the buffer (`fill_extrusion_bucket_builder.ts`
`_generateSideFaces`: `if (isBoundaryEdge(p1, p2)) continue`; `extent_bounds.ts`: an axis-parallel edge at x or y < 0
or > EXTENT). Ours keeps them, but the pixel shader discards everything outside the square by its ground uv (GvClip),
and such a wall stands wholly outside: the same result. A building cut by an edge takes a centroid from each tile's
own part, as MapLibre (`getFillExtrusionPolygonCentroid`, "the vertices of the un-subdivided polygon"). No change.

**The vertical stripes** seen through the Mid-Levels towers (both with and without terrain) are not a fault: the probe
reads OpenFreeMap's live Liberty, whose `fill-extrusion-opacity` is 0.8, and the stripes are the narrow lit walls of
towers behind. The embedded Liberty, vvvv's default, has 1 on purpose (NOTES 11-29, the user's "double faces"), so
vvvv does not show them; the probe differs from vvvv here (it fetches the live style; it has no switch for the embedded one yet). Walls facing away drawn (`GvCull` 0) changed 0.53 % of the pixels, the
depth pass's bias at 0 or 20x none visibly. (A first guess, the far fade `GvFade`, was wrong: `BuildingFade` is off.)

Not measured yet: D5 (the centroid in two bytes, +-0.124 tile) and D7 (a podium and its tower on two centroids).

**Decided 2026-12-20 (the user: "好的，请继续" to the proposal):** the foot 10 m deep as a constant (GlobeVector.sdsl),
the switch removed; E2 not now; D5 and D7 measured only if the user sees them. The user looked in vvvv on 2026-12-21 (the band gone,
section 7).

## 9. Why no refactor follows - what was tested, what was not, when to reopen (2026-12-21)

*Corrected the same day by section 10: three of its reasons do not hold; the question is open again.*

The review of 12-19 suspected the architecture: real geometry raised vertex by vertex (D1) instead of GL JS's drape,
cut coarsely (D2), buildings footed on each corner (D3). The refactor of section 4 was to follow if the experiments
showed it was needed. They did not. This section is the reasoning, so that the question is not opened again from
the same symptoms without new numbers.

**1. Every symptom the user reported had a cause that was not the architecture.**
- The 12-19 views (labels under the ridge, buildings shooting up, tilted roofs, sunk roads): bugs, fixed that day
  (section 1).
- The Peak Tram's black band: the 404 bug (section 7) - nothing was drawn there, 11167 px of clear colour; after the fix
  6 px; the user looked in vvvv on 12-21: gone. Section 2 had guessed D2 (the coarse cut); the guess was wrong.

**2. The architecture's suspected weakness was measured, and is small where the user works.** E1's measure (section 6)
reads the GPU's own heights straight from above: the ground layers' depth minus the ground mesh's, per pixel. It was
checked against a cut known to be bad (16 cells: buried > 2 m at the Peak 0.2 % -> 21.6 %), so it can go red.
In Hong Kong, Chongqing and San Francisco at most 0.3 % of the pixels are off the ground by more than 2 m, and at most
0.1 % anywhere by more than 10 m. A cut four times finer cost 2.7 - 4.7x the GPU memory (Matterhorn 108 -> 505 MB, Repulse
Bay 181 -> 491 MB) and changed Hong Kong not at all.

**3. The drape (E2) would fix what is left only in the Alps, at the price of a second architecture.** Its gain is
fills and lines exactly on the ground; on the numbers of point 2 there is almost nothing to gain at street level in
the cities measured. Its costs, from GL JS's own code (section 5): a texture of 2048 px per terrain tile, re-drawn
when a tile or the zoom under it changes; lines blurred in near pitched views (listed in RESEARCH-TERRAIN); and
the depth of the ground layers, which vvvv's shared scene needs (D4, the one difference the host forces), would have
to be rebuilt. The user decided "E2 not now" on these grounds (12-20).

**4. The buildings needed one constant.** E3 (section 8): real gaps under walls at most 0.04 % of the picture (Chongqing);
the foot 10 m into the ground as MapLibre's basement closes them; a control run (2 m against 2 m) changed 0 px. The tile
edge (D6) gives MapLibre's result through GvClip (read in the code, not counted in pixels).

**Not tested - the limits of this decision:**
- **E2 was never built or measured.** "Not now" is an inference from E1's numbers and GL JS's costs, not a test.
- **The Alps are not good**: at the Matterhorn lines float > 2 m on 7.3 % and are buried on 3.0 % of their pixels; a finer
  cut moves that to 5.9 / 1.8 %. The error is in the lines' heights from the vector tile's DEM table (D8), not the cut;
  not measured further.
- The height measure looks from above: it counts heights, not what a pitched view shows (a road hidden by a ridge in
  front of it is correct; shimmer, z-fighting, aliasing are not counted).
- Section 4 asked for a second agent's review of each experiment and for frame times (`GpuTimer`): neither was done.
- D5 (the centroid in two bytes) and D7 (a podium and its tower) not measured; the transient step while a 404 climbs not
  measured.
- Seven views. Other cities (steep and dense: Lisbon, Valparaiso, La Paz) not drawn.

**Reopen the drape (E2) or a refactor only with new numbers:** a view the user reports where roads or fills visibly
leave the ground, drawn offscreen (Probe-View) and measured from above with `VLGLOBE_HEIGHTS=2`; if its pixels off by
more than 2 m are well above the table of section 6 and a finer cut does not fix it, build E2 behind a switch and
measure it as section 4 says. Before suspecting the architecture for a hole or band, check the data first (section 7:
the DEM tiles asked and loaded under the view).

## 10. A second look, by three independent agents: section 9 corrected (2026-12-21)

The user asked why MapLibre's drape looks good and ours was judged bad, and whether the fault is the method or our
implementation. Three agents worked in parallel without each other's or my conclusions: MapLibre and Mapbox from their
source and issues; other engines and papers; and a review of our own code. Their reports (with a citation for each
claim) were written to the session's scratch folder; what follows is what changes the picture.

**The premise of the question.** We never built GL JS's drape. What the user judged on 11-24 was a CPU painter
(section 3). There is no "our drape" to compare with MapLibre's.

**Section 9 was wrong in three places:**
1. *"A drape would have to rebuild the ground layers' depth (D4)."* False. Fills, lines and rasters only read depth
   (`DepthStencilStates.DepthRead`, VectorRenderer.cs, the fill, line and raster pipelines); the depth the user's
   entities meet is the opaque ground mesh's. A drape changes nothing there. What stays either way is the lift and the
   0.75 depth-span pull: a drape in this host is still a transparent pass over the opaque mesh, as the raster layers are.
2. *"A second architecture."* Overstated. Half of a drape exists: every raster layer is already a pass on the globe
   tile's ground grid, sampling a texture through a rectangle with anisotropic filtering (GpuVectorTiles.cs). The other
   half largely exists: `DrawFrame(flat: true)` draws the same buckets flat (the MapLibre render-test path, 329 passing),
   and ShadowPass.cs renders into a texture inside the renderer. A draped vector layer is a raster layer whose texture
   we draw ourselves. Estimated ~1000 lines behind a switch (the reviewer's inference).
3. *"Heights within 2 m for 99.7 % in cities"* favours B by the choice of views: Mapterhorn stops at z12 in Hong Kong
   (~18 m a DEM pixel), so a cut of ~35 m spans one or two DEM pixels and cannot be far off. The one view on fine data,
   the Matterhorn, is the bad row. No view was at street level on a fine DEM (Zurich, San Francisco, Tokyo), and only
   the > 2 m and > 10 m bins were reported, where at street distance 0.5 m decides what is seen.

**Why MapLibre looks good:** it never brings the camera to street level (default max pitch 60, zoom 22 ~ tens of metres
up), and that is where a drape is weakest. Its own record is mixed: until PR #7549 (2026-05) the texture cache hit
0.2 % (after: 94.6 %, at twice the GPU memory); a maintainer, #7363 (2026-03): "the terrain performance was never
good"; one texture stack per run of draped layers - OpenFreeMap Liberty, our default, makes 3 from z16 (#8377,
~235 MiB a stack for 11 tiles at 2048 px); open #4703 and #9335 are both low and highly pitched views. Mapbox caps
the drape at 1024 px, draws draped layers before everything else (fills end under symbols, #11829), and since v3.5
draws elevated lines as geometry (`line-z-offset`, not draped). MapLibre opened #9414 on 2026-12-20 to add lines at a
height - with z-fighting near the ground and translucent lines' depth among its open tasks, the very problems B has.

**What the other engines do** (report B): every mature engine ships two paths for one data model, draped and real
geometry with a height reference (Cesium HeightReference, ArcGIS elevationInfo, Google AltitudeMode, osgEarth,
deck.gl). Cesium moved from shadow volumes (fill-rate bound, #9533) to a per-tile GPU vector lookup for vector tiles
in 2026 (#13325, #13577): segments in textures, coverage computed in the terrain's pixel shader - a drape without a
resolution limit; osgEarth added the same in November 2026. Vaaraniemi 2014 measured: on a 5 m DEM geometry costs less
for identical quality; on 0.8-1 m DEMs geometry "cannot provide adequate quality".

**Where that leaves the decision:** B is not broken where it was measured, and the drape is not proven better; neither
was tested where they differ - street level on a fine DEM, pitched. The drape's known weakness is exactly there (blur,
memory, re-rendering while moving); B's is there too (z-fighting, lines in the tangent plane of the sphere, not the
slope - inferred from `Frame` in GlobeVector.sdsl, not measured). The question is open and is decided by a fair E2:
street-level views on a fine DEM, pitched; B, a full drape and a hybrid (fills and background draped, lines kept as
geometry); 0.5 m bins; sharpness in pitched captures; GPU time and re-render cost while panning; 512 and 1024 px; a
second reviewer; then the user's look.

## 11. E2, measured: the drape against B at street level - B stays (2026-12-21, the user's decision)

**What was built** (branch `experiment/e2-drape`, 4db20fc + 95ad6b1, not merged): `DrapePass.cs` behind
`VLGLOBE_DRAPE` (0 off, 1 full: fills and lines draped, 2 hybrid: fills draped, lines kept as geometry). Under terrain
the ground layers of each shown globe tile are drawn flat (`DrawFrame(flat: true)`) into a texture with mipmaps
(`VLGLOBE_DRAPE_SIZE`, 512), one per run of draped layers (a stack, as GL JS), laid on the tile's ground grid by the
raster pass (premultiplied). When a texture is drawn again is MapLibre's `prepareForRender` (render_to_texture.ts,
main 2026-12): a missing one at once; one whose paint differs kept while the zoom changes, then one a frame
(`VLGLOBE_DRAPE_BUDGET`, 1). The probe's `VLGLOBE_E2=1` times frames on the GPU by timestamps
(`GpuFixtureRenderer.LastGpuMs`), standing and moving (25 frames zooming in, 25 panning), and counts the frames until no
texture is stale. Run as vvvv draws: `VLGLOBE_SRGB=1` (linear blending), MSAA 4.

**Eight views** at street level, pitched 60-72 degrees, eye 100-1750 m: Zurich (twice, z18 and z19.5), San Francisco
(twice, the low one 100 m up), Nagasaki, Zermatt, Lisbon, the Mid-Levels.

| | B (today) | full 512 | hybrid 512 | full 1024 |
|---|---|---|---|---|
| texture memory | 0 | 0.8-1.7 GB | 0.34-0.78 GB | 3.3-6.7 GB |
| frames after a zoom stops until every width is right | 0 | 417-719 (7-12 s) | 0-23 | as 512 |
| one frame drawing every texture again (GPU) | - | 56-130 ms | 38-120 ms | 65-140 ms |
| pixels differing from B (> 12) | - | 1.8-6.4 % | 0.1-1.6 % | as 512 |
| ground sharpness far / near (mean gradient, B = 1) | 1 | 0.93-0.98 / 0.91-1.02 | 0.96-1.00 / 1.00 | as 512 |

- **1024 px brings nothing**: its sharpness equals 512's to two decimals (a near tile covers no more than 512 px on
  screen), at four times the memory.
- **The full drape's cost is the paint at the camera's zoom**: Liberty makes 3 stacks, and every zoom-dependent width
  makes a texture stale; at MapLibre's one a frame they take 7-12 s to come right, all at once a 56-130 ms frame.
- **Most of the full drape's difference from B is line width, not place.** B extrudes lines in screen pixels at every
  depth (DESIGN-GPU-VECTOR.md); GL JS extrudes in tile units, so a near road is wider (`line.vertex.glsl` 80-81,
  maplibre-gl 6.15: `dist / u_ratio` inside `projectTile`). The drape, drawing in tile units, shows GL JS's widths.
  A difference of its own, whatever the ground layers are drawn with (D13 below).
- **GPU time decides nothing.** Offscreen the same still frame measured 7 to 57 ms (30 frames, the GPU idling at
  210 MHz between them); medians: B 39-56 ms, the drapes 32-48 ms, within that spread. A frame time is read in vvvv.
- The drape's CPU time while moving (20-50 ms against B's 5-25) is this prototype's (every item mapped to every square
  on the main thread), not the method's.

**The deciding measure: B's heights from above, 0.5 m bins** (`VLGLOBE_HEIGHTS=2`, section 6's measure, a square of
500-940 m round each view's centre). Buried and floating together:

| view | eye | fills > 0.5 m | fills > 2 m | lines > 0.5 m | lines > 2 m | > 10 m |
|---|---|---|---|---|---|---|
| Zurich z18 | 516 m | 3.4 % | 0.2 % | 4.2 % | 0.5 % | 0 |
| Zurich z19.5 | 452 m | 3.7 % | 0.2 % | 4.3 % | 0.6 % | 0 |
| San Francisco z19.5 | 100 m | 3.3 % | 0.4 % | 5.6 % | 0.2 % | 0 |
| San Francisco z18 | 174 m | 3.7 % | 0.6 % | 6.1 % | 0.1 % | 0 |
| Nagasaki | 125 m | 0.3 % | 0 | 1.0 % | 0 | 0 |
| Zermatt | 1746 m | 2.1 % | 0.04 % | 5.5 % | 1.4 % | 0 |
| Lisbon | 148 m | 0.9 % | 0.2 % | 5.0 % | 0.1 % | 0 |
| Mid-Levels | 416 m | 7.5 % | 0.3 % | 8.7 % | 0.2 % | 1 px |

The rule agreed before the measure: few pixels off by more than 0.5-2 m -> B stays; fills off -> hybrid; lines off
-> lines at a height (Mapbox's `line-z-offset`, MapLibre #9414), not a full drape. Fills and lines off by more than
2 m are at most 0.6 % and 1.4 %; the 0.5-2 m between is covered by the ground pass's 0.75 depth-span pull, which is why
the hybrid's picture is within 1.6 % of B's. In San Francisco's low view B's roads looked thin and broken beside the
drape's: lines off by more than 2 m there are 0.2 % - it is the width (D13), not the ground.
Not checked: the finest DEM zoom under each view tile by tile (Zurich and San Francisco have Mapterhorn's fine data;
under the Mid-Levels a z14 tile answers 404).

**Decided by the user 2026-12-21: B stays; no drape, full or hybrid.** The branch is kept, not merged: reopen it only
with a view where B's heights from above (> 2 m) are well above this table. Next: D13, lines' width in tile units as
GL JS.

**D13 (new): lines keep their screen width at every depth; GL JS's widen towards the eye.** Found by E2. Not forced
by the host.

## 12. D13 and D14: the zoom at the view's centre, lines in tile units (2026-12-21)

**D14 (found while fixing D13): our style zoom was the eye's height, GL JS's is the view's centre.** GlobeNode took the
zoom at which the style is evaluated (widths, sizes, minzoom/maxzoom, label perspective) from the metres per pixel at the
eye's height above the SPHERE, straight below the eye. GL JS takes it at the centre point: `cameraToCenterDistance =
0.5 / tan(fov / 2) * height` px along the view axis (maplibre-gl 6.15 `geo/transform_helper.ts:610`); the eye's height is
derived from it (`mercator_transform.ts:1018-1019`); the style is evaluated once a frame at that zoom (`ui/map.ts:4415`);
labels' perspective ratio is `0.5 + 0.5 * cameraToCenterDistance / distance` (`symbol/projection.ts:205`); with terrain
the centre is where the view's ray meets the ground (`transform_helper.ts:637-664`). Mapbox v3 the same; the eye's
altitude only limits the camera. Cesium and 3D Tiles have no style zoom (screen-space error per tile). Two errors in ours:
- under a tilt the eye's height is the centre distance x cos(tilt): on flat ground the zoom came out up to 1.2 levels
  HIGH at 65 degrees (Zurich without terrain: hash 18.00, ours 19.00), labels' ratio low (small text);
- over terrain the height was above sea level, not the ground: the zoom came out LOW (Zurich at 418 m: 16.61 for 18.00;
  Zermatt at 1600 m: 14.89 for 17.50) - the user's "the text looks small, and zooming in loads new tiles".

**Fixed** (branch `feature/line-width-tile-units`): the zoom and the labels' distance from the GlobeCamera's own centre
point (`GlobeView.HeightScene`, the eye to the centre that `centerClampedToGround` puts on the ground); a plain
OrbitCamera keeps the eye's height. The probe's zooms now equal the hash's: 18.00, 19.50, 17.20.
Lines (D13): extruded as wide on the ground at every depth, the style's pixels at the centre's depth
(`GvLineCentre`), their edge ramp kept a screen pixel - GL JS's `dist / u_ratio` and `v_gamma_scale`.
`VLGLOBE_LINE_CENTRE=0` brings both back as they were.

**Checked against GL JS itself**: MapLibre 6.15 + Liberty in headless Chrome (Playwright), the same hash, 1265 x 808,
pixel ratio 1, fov 45, no terrain, beside the probe's picture before and after. After: the same POIs shown and label
sizes close to GL JS's; before: labels and icons clearly smaller. Still different, not this: GL JS's buildings taller and
lighter (light and heights - not measured). The tile selector needed nothing: it chooses each tile by its own distance
(screen-space error), about half a level finer at the centre than GL JS's floor of the zoom.
Tests: 480 pass either way; MapLibre's GPU render tests 329 either way - every pitched fixture is unsupported by the
harness, so they neither prove nor disprove this.

**The user's look in vvvv (Hong Kong in 3D), 2026-12-21: "更加合理了".** Then every other use of the eye's height was
read (`eye.Length - radius` and kin): the raster and vector tiles' choice never used it (TileSelector: each tile by its
own distance, a texel's size on screen - MapLibre's `coveringTiles` main term `centre zoom + log2(d_centre / d_tile)`,
`covering_tiles.ts:153-158`, without its cos(fov/2) factor and its pitch / tile-count limit; raster rounds there too,
`raster_tile_source.ts:83`); the clip planes use the height above the ground, as GL JS limits its camera. Two used the
height above SEA LEVEL and now use the height above the ground under the eye: the vector tiles' floor reach
(Zermatt: 96 tiles instead of 160) and the shadows' reach. The fog is off (`VectorRenderer.Fog`, since 2026-11); its
reach was the floor reach's origin. Not taken over yet, for performance only: GL JS's cos(fov/2) factor and its limit of
~9.3 zoom levels on screen at a high pitch.

## 13. E3 closed: D5 and D7 measured (2026-12-21) - neither changes anything

**D5, the way to a building's centroid in two bytes** (+-127/1024 of a tile). Counted where the bytes are written
(`CentroidStats`, `VLGLOBE_CENTROIDS=1`, the probe's `CENTROIDS` line): every building vertex of the tiles built for
18 views (Hong Kong x7, Chongqing, Tokyo x2, Fuji, Twin Peaks, Zurich, San Francisco x2, Nagasaki, Zermatt, Lisbon).
A data measure, not a shader's: it says which vertices stand on a ground sampled at the wrong place, not how the roof
looks. Clamped: 0 in 9 views, <= 0.01 % in 8 (2-57 vertices, short by 7-155 m of a z14 tile), 0.22 % in one (Tokyo
z14.82: far, coarser tiles, flat ground - the shortfall there is in z14 metres, larger in a z12-13 tile). Only buildings
longer than ~250 m are affected, on ground that rises along them. The rounding (+-1/2048 tile, ~1 m) is below the DEM's
pixel. **Not worth the 4 bytes a vertex (28 -> 32, +14 % of every building's memory) Mapbox's `a_centroid_pos` costs.**

**D7, covered walls left out** (Walls.cs, 2026-11-29 against flicker): on terrain a podium and its tower stand on two
centroids, so a dropped wall might leave a gap. Drawn with every wall kept (`VLGLOBE_KEEP_WALLS=1`) against today, 7
hilly views with terrain (Mid-Levels, the Peak, Kowloon, Repulse Bay, Chongqing, Twin Peaks, Lisbon): pixels changed by
more than 100 (sum of RGB) 0-139 of 1 022 120 (<= 0.014 %); in Kowloon's crop they are slivers where two coplanar walls
now both draw, not ground showing through. **No gap to close; the drop stays.**

**E3 is closed, and with it the plan of section 4:** E0 done (section 7), E1 set aside (6), E2 measured and decided:
geometry stays (11), E3 the foot at 10 m (8), D6 as MapLibre (8), D5 and D7 nothing to do (13); the refactor turned out
to be D13/D14, the zoom at the view's centre (12). Left of the review, not on its path: GL JS's buildings taller and
lighter than ours (unmeasured), and two performance points of GL JS's tile choice (section 12, the user's look).
