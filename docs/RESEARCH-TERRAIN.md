# Terrain: data and algorithms (research for 0.2, 2026-11-28)

Asked by the user after 0.1.0-alpha: "我想要支持地形，但是我不知道我们使用什么数据源比较，然后也不太知道用什么样的
算法来做比较好". This replaces the 0.1-era terrain notes (RESEARCH-0.1 section 4, ROADMAP 0.2), written when
imagery was the tiles' own material. Since 2026-11-24 every layer is a separate GPU pass, which changes the answer.

Sources were read from code: MapLibre GL JS `main` da63c2e (6.20.0), Mapbox GL JS `main` 1511bc5 (3.37),
CesiumJS 49f9cfe, deck.gl 0f9cff0, loaders.gl, iTowns. Data endpoints were probed live (Tokyo Station tile).
**UNVERIFIED** marks what was not read or probed.

## 1. Data

| source | access | encoding | zoom / resolution | DTM/DSM | terms | verdict |
|---|---|---|---|---|---|---|
| **Mapterhorn** (O. Wipfli, Protomaps; NLnet grant; since 2025-09) | `https://tiles.mapterhorn.com/{z}/{x}/{y}.webp`, TileJSON `/tilejson.json`; PMTiles at download.mapterhorn.com | Terrarium, lossless WebP, **512 px**, XYZ Web Mercator | global 30 m (Copernicus GLO-30); national LiDAR 0.25-2 m in most of Europe, US, CA, AU, NZ, **Japan GSI 1/5/10 m (Tokyo to z16)**; missing tiles 404, overzoom the parent | national DTM, global fill a DSM | no licence of its own, commercial use OK, no rate limit "currently", offline caching per source licences | **default** |
| AWS Terrain Tiles (Mapzen/Joerd) | `https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{z}/{x}/{y}.png` | Terrarium PNG 256 | z0-15, mostly SRTM ~30 m; z15 oversampled | mixed | open sources, Joerd's attribution list | fallback; **has bathymetry** (ETOPO1); frozen, coast artifacts; MapLibre's examples moved off it to Mapterhorn |
| Japan GSI 標高タイル | `https://cyberjapandata.gsi.go.jp/xyz/{dem_png,dem5a_png,dem1a_png,...}/{z}/{x}/{y}.png` | GSI PNG: `x = R·2^16 + G·2^8 + B`; `x < 2^23`: h = 0.01x; `x = 2^23` no data; else `0.01(x − 2^24)` | DEM10B z14, DEM5A z15, DEM1A z17 (partial) | DTM | 国土地理院コンテンツ利用規約 (PDL1.0): live use needs the credit "国土地理院" only | optional encoding; Mapterhorn already carries it |
| MapTiler terrain-rgb-v2 | key | WebP RGB | z0-14 | | free plan non-commercial, 100k/month, logo | the user's own key only |
| Mapbox Terrain-RGB v1 / Terrain-DEM v1 | token | `−10000 + 0.1(R·65536 + G·256 + B)` | z15 (frozen 2021) / z14 | | DEM: Mapbox SDKs only | RGB with the user's token; DEM ruled out |
| Cesium ion, Esri Terrain3D, Google 3D Tiles | account | quantized-mesh / LERC / 3D Tiles | | | not for third-party clients, no offline, Google logo and no mixing | ruled out |
| Copernicus GLO-30/90 | COG on AWS, no sign-in | Float32, geographic | 30 / 90 m | DSM | free with notice | source data (in Mapterhorn) |
| GEBCO 2026, ETOPO 2022 | downloads | GeoTIFF/netCDF | ~450 m, with ocean | | public domain / CC0 | bathymetry, if wanted, pre-tiled by us |
| FABDEM, TanDEM-X 90 | | | | | non-commercial / scientific | ruled out |

- **Bring your own DEM**: Terrarium or Mapbox RGB in XYZ / PMTiles / MBTiles, and COG Float32, cover nearly all.
- **Datum**: all the raster sources above are heights above the geoid or a national mean sea level; our sphere has
  no geoid, so "above the sphere" is consistent. Ellipsoidal quantized-mesh would be off by the geoid (tens of m).
- **Attribution**: Mapterhorn's per-source list is long (151 entries); the line links mapterhorn.com/attribution.
  The wording owed for derived GSI data (測量法 approval number) is in its LICENSE.pdf, UNVERIFIED.
- WebP decode: SkiaSharp does it.

## 2. How the engines do it

| | MapLibre 6.20 | Mapbox 3.37 | Cesium | deck.gl |
|---|---|---|---|---|
| ground mesh | one shared 129 × 129 grid, displaced in the vertex shader (`get_elevation`, manual bilinear of 4 texel fetches) | 128 grid + vertex morphing between DEM levels | per tile on the CPU in workers; upsampled parent meshes stand in | Martini / Delatin per tile |
| DEM level | one zoom coarser than the render tile (`deltaZoom = 1`) | similar | own quadtree by screen-space error 2 | |
| cracks | skirts, length "divide by 5 … trial & error"; 2-px border filled from own edge, then neighbours (`backfillBorder`) | skirts + morphing | skirts; `TerrainFillMesh` stitched stand-ins | skirts `meshMaxError·2` |
| fills, lines, rasters | **render-to-texture** per terrain tile (1024²), stacks of consecutive 2D layers, 150 cached, one re-render a frame | everything drapes on the globe (`requiresDraping`); "elevated" lines are real geometry, **tessellated every EXTENT/64** | rasters multi-textured on the mesh (as ours); vectors by **shadow volumes** (GroundPrimitive, GroundPolylinePrimitive reads the globe depth) | drape = offscreen texture per tile; offset = shared height map read in the vertex shader |
| symbols, circles | elevation sampled per vertex, occlusion against a terrain depth texture | | CPU `updateHeight` callback when a tile arrives | offset mode |
| 3D buildings | lifted by the elevation **at the centroid**, a 10 m "basement" so they do not hang over slopes (the centroid confirmed 12-19 from its bucket; the 10 m not re-read: REVIEW-TERRAIN D3) | | | |
| picking | CPU raycast against the DEM since 6.6 (bracket by min/max, step, bisect) — "full DEM resolution, no GPU stall" | CPU raycast | CPU triangles of the rendered mesh | |
| camera | raised by pitch and zoom in Mercator; **"On a globe the camera is left where it is"** | | eye kept ≥ ground + minimum, ≤ 10 % change a frame | |

Classical LOD (clipmaps, CDLOD, chunked LOD, geomipmapping, RTIN): clipmaps want one continuous pyramid and
distort at the poles; geomipmapping needs neighbours' levels; RTIN gives every tile a unique mesh. A shared grid
per tile with skirts (chunked LOD / MapLibre), optionally morphed (CDLOD / Mapbox), is what fits XYZ tiles.

## 3. The fit with VL.Globe

Two surfaces drawn separately coincide only if they evaluate **the same height function at the same points with
the same interpolation**. Our ground is a grid, linear per cell; a fill triangle or line segment spanning cells
cuts through ridges or floats above valleys. The choices:

- **A. CPU-displaced meshes, everything else sampled on the CPU** (Cesium without its shadow volumes). Every vector
  bucket rebuilt when the DEM under it changes: the worker garbage NOTES paid for in 4g. No.
- **B. GPU displacement everywhere**: one `Elevation(tileUv)` in GlobeVector.sdsl, a DEM texture and tile→DEM
  rectangle per draw (as rasters already get an ancestor's image through a rectangle). The raster grid, fills,
  lines, label anchors, building bases all call it. Fills and lines **subdivided along the ground grid's cells**
  (MapLibre's globe subdivision; Mapbox's EXTENT/64) — our edge cut (an eighth of a tile to z10) is the start.
  Buildings: centroid + basement. Picking, placement, camera: a CPU mirror of the sampler (MapLibre's
  `TerrainCoverage` + `raycastTerrain`). Keeps real geometry (crisp lines, the 11-24 decision).
- **C. Render-to-texture drape** (MapLibre, Mapbox). Exact for fills and lines with no density problem, but lines
  blur in near pitched tiles, re-render budgets, and it is the drape the user judged "不太行" on 11-24.
  **Corrected 2026-12-19 (docs/REVIEW-TERRAIN.md section 3):** it is not. The user judged a SkiaSharp painter on the
  CPU drawing into the tile images; GL JS's drape is the GPU drawing geometry into a texture. Option C is open again,
  to be measured against a finer cut of B (REVIEW-TERRAIN experiments E1, E2).
- **D. Shadow volumes** (Cesium) for lines and fills: exact, pixel widths, but stencil passes per layer and the
  scene's depth (read-only in vvvv's transparent stage). A fallback for thin lines only.

**Recommendation: B.** It is MapLibre's mechanism for its 3D layers extended to our 2D ones, and it matches the
architecture already chosen (one shader, per-tile rectangles into a source's images).

What changes in our code, each of which was paid for once:
- **The grid**: `SegmentsFor(zoom) = max(8, 64 >> zoom)` gives 8 segments at street level; terrain needs ~64-128
  (MapLibre 128 on 512-px tiles, one DEM level coarser).
- **The ground's depth**: `GlobeVector.sdsl` writes the sphere's depth per pixel (the overscale fix of 11-23);
  with terrain the depth must be the displaced mesh's (MapLibre: no tile depth written under terrain).
- **The lift** (0.0015 of the distance) and **clip planes** must allow the relief (Everest 0.0014 R).
- **Shadows**: the shadow pass's ground must be displaced too, or buildings cast onto the sphere under the hill.
- **Seams**: 2-px DEM border from neighbours, skirts on the ground grid; a line crossing a border between two DEM
  levels kinks there (MapLibre has the same).
- **Camera**: the floor is ground + Min Height, smoothed (Cesium); we go to street level on the globe, which
  MapLibre does not handle.

## 4. A staging, to be decided

1. **Ground and rasters**: a terrain source (Mapterhorn Terrarium 512, off by default) on Globe/GlobeWindow -
   apart from the layers, as every engine keeps it; DEM textures per tile with backfilled borders; the grid at
   terrain density; displacement, skirts, depth. Judged in the Alps and at Tokyo with OSM only.
2. **Vectors follow**: grid-aligned subdivision of fills and lines, label anchors elevated, buildings on
   centroid + basement, shadows on the ground.
3. **The ground governs**: CPU sampler; camera floor; ScreenToGlobe / Pick raycast; GlobePositionComponent and
   ToGlobe gain "on the ground".
4. **Light and options**: normals from the DEM for SunLight, hillshade, Exaggeration, encodings (Terrarium /
   Mapbox RGB / GSI), the user's own XYZ or PMTiles; bathymetry if wanted.
