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
| D2 | how finely fills and lines are cut | MapLibre `subdivision.ts` along a grid; Mapbox elevated lines every EXTENT/64 (repo) | every edge longer than 1/64 of the vector tile (`TerrainCells = 64`): ~38 m at z14 data; street-level ground cells are metres; fill triangles split by their longest edge, not along the mesh | Mapbox's number taken over, not measured | **no** - a desktop GPU takes 10x the vertices; the cost is worker garbage (11-29: 24x the vertices when cut per cell) | roads buried under ridges, floating over valleys; **likely the Peak Tram's black band** (open) |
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
