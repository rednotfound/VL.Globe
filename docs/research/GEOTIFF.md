# GeoTIFF / COG on VL.Globe: a survey (2026-12-23)

Every quote below was read from the page named. Points marked **[unverified]** were not confirmed from a primary source in this session.

## 1. What a GeoTIFF / COG holds that matters for display

### 1.1 GeoTIFF (OGC GeoTIFF Standard 1.1, OGC 19-008r4, 2019-09-14)
Source: https://docs.ogc.org/is/19-008r4/19-008r4.html

| Tag / key | ID | What it does |
|---|---|---|
| GeoKeyDirectoryTag | 34735 | mandatory: "The GeoKeyDirectoryTag SHALL have ID = 34735." Holds the GeoKeys |
| GeoDoubleParamsTag / GeoAsciiParamsTag | 34736 / 34737 | parameters of the keys |
| ModelPixelScaleTag | 33550 | pixel size in X, Y, Z |
| ModelTiepointTag | 33922 | "SHALL have 6 values for each of the tiepoints" (raster i,j,k → model x,y,z) |
| ModelTransformationTag | 34264 | 4×4 matrix, "The terms SHALL be in row-major order." (rotated/sheared rasters) |
| GTModelTypeGeoKey | 1024 | 1 = projected 2D, 2 = geographic 2D, 3 = geocentric, 32767 = user-defined |
| GTRasterTypeGeoKey | 1025 | 1 = PixelIsArea, 2 = PixelIsPoint (half-pixel shift matters at street level) |
| GeodeticCRSGeoKey | 2048 | EPSG geographic code (1024–32766) |
| ProjectedCRSGeoKey | 3072 | "values in the range 1024-32766 SHALL be EPSG Projected CRS Codes"; 32767 = user-defined |

Rule: "One of ModelTiepointTag or ModelTransformationTag SHALL be included in an Image File Directory (IFD)." The common case (north-up) is one tiepoint + pixel scale, which is an affine geotransform. A user-defined CRS (32767) needs its parts read from more keys; with PROJ (VL.PROJ/SharpProj) these can be turned into a CRS. For the common case an EPSG code is enough.

**Nodata** is not in the GeoTIFF standard. GDAL: "GDAL stores band nodata value in the non standard TIFFTAG_GDAL_NODATA ASCII tag (code 42113)" (https://gdal.org/en/stable/drivers/raster/gtiff.html). With other profiles it goes into a side-car `.aux.xml`. Masks (an internal mask IFD) also exist; maplibre-cog-protocol gives the mask priority over nodata (see 2.3).

**Bands and types** (standard TIFF: SamplesPerPixel, BitsPerSample, SampleFormat): the two cases a display has to handle are uint8 RGB(A) (imagery: show as it is) and one band of int16/uint16/float32 (DEM, temperature, NDVI: needs a value range and a colour ramp). Palette images (PhotometricInterpretation = palette) are a third, easy case.

**Compression.** The GDAL GTiff driver lists "JPEG/LZW/PACKBITS/DEFLATE/CCITTRLE/CCITTFAX3/CCITTFAX4/LZMA/ZSTD/LERC/LERC_DEFLATE/LERC_ZSTD/WEBP/JXL/NONE". A reader has to choose which of these to support. Deflate, LZW and JPEG cover most files. ZSTD, WebP and LERC are common in newer COGs **[unverified: how common]**.

### 1.2 COG (OGC Cloud Optimized GeoTIFF Standard 1.0, OGC 21-026, 2023-07-14)
Source: https://docs.ogc.org/is/21-026/21-026.html. cogeo.org: "A Cloud Optimized GeoTIFF (COG) is a regular GeoTIFF file, aimed at being hosted on a HTTP file server … with an internal organization that enables more efficient workflows on the cloud", by "leveraging the ability of clients issuing HTTP GET range requests to ask for just the parts of a file they need."

- Req 2: "All Image File Directories (IFD) in a COG file SHALL be organized into tiles (instead of strips)"
- Req 7: "A COG file SHALL have square tiles (TileWidth=TileLength)". Rec 4B: "Recomended values are 256, 512 or 1024" (sic)
- Req 8A: "A COG file SHALL contain reduced resolution subfiles each one reducing the resolution by a minimum factor of 2". The smallest one is one tile across or down.
- Rec 3A: the IFDs come first, then the tile offsets, then the data from the smallest overview to full resolution. The aim is "allowing readers to fetch the entire TIFF header (including all IFDs for all subfiles) in a single request".
- Compression: "LZW or JPEG", with ZSTD, DEFLATE, WEBP, LERC and LERC_ZSTD also named. The list is not fixed.

What this means for the globe: a COG is already a tile pyramid (overview = zoom level, internal tile = tile). It just is not on the Web Mercator grid unless the file is in EPSG:3857 and aligned to it.

## 2. How others display it

| Library | GeoTIFF reading | Single-band colouring | Reprojection | Nodata |
|---|---|---|---|---|
| **OpenLayers** `ol/source/GeoTIFF` + WebGLTile layer | built in (geotiff.js); COG by range requests (`maxRanges`, `blockSize`, `cacheSize`) | style expressions on the GPU: `['interpolate', ['linear'], value, stop, color, …]`; band math `['band', n]` | `projection`: "If not provided, the GeoTIFF metadata will be read for projection information"; a COG in another projection is drawn over other layers (example cog-projection, `fromProjectionCode()`) | `nodata`: "Values to discard … When provided, an additional alpha band will be added to the data." |
| **deck.gl** `BitmapLayer` | none; one image + `bounds` `[left, bottom, right, top]` | none | `_imageCoordinateSystem` 'lnglat' or 'cartesian' (Web Mercator); otherwise "uniformly stretched" | none |
| **deck.gl-raster** (Development Seed, MIT) `COGLayer`, `MultiCOGLayer` | own `@developmentseed/geotiff` on `@cogeotiff/core`; `range-reader` "coalesced HTTP byte-range reads" | "Applying colormaps for paletted images"; colour mapping on the GPU | "GPU-based raster reprojection from most projections … Instead of per-pixel transformation, the library generates an adaptive triangular mesh that warps texture coordinates." "not been tested on polar projections" | "Filtering out nodata values", "Applying nodata masks" |
| **MapLibre** + `maplibre-cog-protocol` (geomatico) | `cog://` custom protocol, geotiff.js, "Only the parts of the file needed by the current map view are fetched and decoded, in the browser" | `#color:<colorScheme>,<min>,<max>,<modifiers>` (ColorBrewer/CARTOColors; `c` continuous, `-` reverse, `t` transparent out of range); min/max "required if we want predictable results" | none: "COGs must be in EPSG:3857 (Web Mercator)… reading a COG in any other projection throws an error." | mask band first; else "pixels whose color bands all equal `noData` are rendered fully transparent"; nodata matched "before `scale` and `offset` are applied"; "`NaN` is the ideal `noData` value for float data". DEM: `#dem` encodes into "Mapbox Terrain-RGB" for `raster-dem` |
| **CesiumJS** | not built in: a Cesium staff reply says tif imagery is not supported directly, and points to Cesium ion tiling (forum, via search, https://community.cesium.com/t/how-to-load-tif-imagery/25160) | third-party `tiff-imagery-provider` (hongfaqiu): band maths, "multi mode color rendering", WebGL | 4326/3857; others through a `projFunc` with proj4, described as "experimental" | **[unverified]** |
| **QGIS** | GDAL | renderers: "Multiband color", "Paletted/Unique values", "Singleband gray", "Singleband pseudocolor", "Single color", "Hillshade", "Contours". Min/max: "Cumulative count cut … `2%` to `98%`", "Min / max", "Mean +/- standard deviation x". Ramp interpolation: Discrete, Linear, Exact | (the page tells you to reproject with Processing; QGIS reprojects on the fly **[unverified on that page]**) | (GDAL nodata) |

Sources: https://openlayers.org/en/latest/apidoc/module-ol_source_GeoTIFF-GeoTIFFSource.html, https://openlayers.org/en/latest/apidoc/module-ol_source_GeoTIFF.html, https://openlayers.org/en/latest/examples/cog-colors.html, https://openlayers.org/en/latest/examples/cog-projection.html, https://deck.gl/docs/api-reference/layers/bitmap-layer, https://developmentseed.org/deck.gl-raster/docs/intro/, https://github.com/geomatico/maplibre-cog-protocol, https://github.com/hongfaqiu/TIFFImageryProvider, https://docs.qgis.org/latest/en/docs/user_manual/working_with_raster/raster_properties.html. @loaders.gl/geotiff: its docs page came back empty, so nothing about it is claimed here **[unverified]**.

**The pattern they share:**
1. The raw values go to the GPU as they are (float textures). Normalising (min/max → 0..1), the ramp (interpolate with linear or discrete stops) and the nodata alpha all happen in the fragment shader. Then a change of the value range or the ramp costs no re-decoding. OpenLayers and deck.gl-raster both do this.
2. A value range has to be given or computed. QGIS's default is a 2–98 % cumulative cut. OpenLayers normalises by "raster statistics or `min` and `max`".
3. Reprojection is one of three things: none (the file must be 3857, as in maplibre-cog-protocol), a closed-form formula for 4326/3857, or any CRS through **an adaptive triangle mesh whose vertices are projected on the CPU and whose texture coordinates warp the image** (deck.gl-raster; OpenLayers' raster reprojection also triangulates **[unverified: not read this session]**). Nobody reprojects per pixel through PROJ on the GPU.

## 3. .NET libraries (Windows x64, .NET 10)

| NuGet id | Latest / date | License | Native | Compressions | GeoKeys | COG over HTTP | Notes |
|---|---|---|---|---|---|---|---|
| **BitMiracle.LibTiff.NET** | 2.4.660, 2024-12-19 | New BSD (BSD-3 text on https://bitmiracle.github.io/libtiff.net/help/articles/license.html) | none, netstandard2.0, no deps | codec files: CCITT, Deflate, JPEG, OJPEG, LZW, PackBits (+ predictor). No ZSTD/WebP/LERC seen in `LibTiff/Internal` (listing may be partial) | reads raw tags. Built-in GeoTIFF tag constants **[unverified]**; you parse the key directory yourself (simple) | needs a Stream: a range-request Stream would have to be written **[unverified that it reads lazily enough]** | 45.6 M downloads; 25 open issues; last release 2 years ago: maintained slowly |
| **MaxRev.Gdal.Core** + **MaxRev.Gdal.WindowsRuntime.Minimal** | 3.13.4.708, 2026-12-22 (GDAL 3.13.4, PROJ 9.9.0, GEOS 3.14.1) | MIT (package) | runtime nupkg 45.37 MB | whatever GDAL is built with. Driver list: GTiff rw+uvs; WEBP, JPEG, JPEGXL drivers present; LERC/ZSTD inside GTiff not confirmed **[unverified]** | full (CRS as WKT) | `/vsicurl/` through virtual IO (`v` flag on GTiff) | `GdalBase.ConfigureAll()` once; COG driver is write-only (COGs are read by GTiff); ~2.4 M downloads, actively released. **Risk:** it ships its own PROJ 9.9 next to SharpProj's PROJ 9.5 in one vvvv process. Two native `proj` DLLs in one process **[unverified: conflict or not]** |
| **SixLabors.ImageSharp** | 4.1.4, 2026-11-24 | Six Labors Split License (terms not read here **[unverified]**: commercial use may need a paid licence) | none | TIFF decode: LZW, Deflate, JPEG, old JPEG, WebP; tiled decode; 32-bit float grey/RGB(A); 16-bit RGB | the Geo tags are listed in its private-tag table, with no support marked | no | licence and missing GeoKey support count against it |
| **geotiff.net** | 1.5.0-alpha, 2026-06-21 | MIT | none (deps AWSSDK.S3, BitMiracle.LibJpeg.NET, Rationals, SharpCompress) | "Deflate, packbits, LZW and JPEG" | "geotiff specific tags" | "Asynchronous streamed reads from AWS, HTTP servers and filesystems" ("An extended port of geotiff.js to .Net") | 703 downloads, prerelease; pulls AWS SDK |
| **GeoTiffCOG** (GitHub only) | – | MIT | – | – | – | reads a value at a lat/lon from a local file or a COG | a console library, no NuGet: not a candidate |
| **SharpProj** | 9.5001.295, 2025-03-04 | Apache-2.0 | PROJ only, no GDAL listed | – | – | – | already under VL.PROJ: use it for CRS → lon/lat |

Sources: https://www.nuget.org/packages/BitMiracle.LibTiff.NET, https://github.com/BitMiracle/libtiff.net, https://www.nuget.org/packages/MaxRev.Gdal.Core, https://www.nuget.org/packages/MaxRev.Gdal.WindowsRuntime.Minimal, https://raw.githubusercontent.com/MaxRev-Dev/gdal.netcore/main/tests/gdal-formats/supported_drivers.md, https://www.nuget.org/packages/SixLabors.ImageSharp, https://raw.githubusercontent.com/SixLabors/ImageSharp/main/src/ImageSharp/Formats/Tiff/README.md, https://www.nuget.org/packages/geotiff.net/, https://github.com/oshawa-connection/geotiff.net, https://github.com/fabric-io-rodrigues/GeoTiffCOG, https://www.nuget.org/packages/SharpProj

No pure-managed .NET COG reader with documented HTTP range requests and broad compression support turned up. geotiff.net is the nearest, but it is a prerelease.

## 4. vvvv community
- nuget.org search "VL geotiff": **0 packages**.
- forum.vvvv.org search "gdal": no result page returned to the fetcher. A web search found no thread on GeoTIFF/GDAL in gamma. Nothing exists as far as this search reaches **[the forum search itself was not readable: unverified]**.

## 5. Recommendation sketch

### Minimal path (one node, local file)
- **Reader:** BitMiracle.LibTiff.NET: managed, BSD, no native DLL (nothing to collide with in the vvvv process), reads tiled/striped, Deflate/LZW/JPEG/PackBits, 8/16/32-bit and float samples. Parse 33550/33922/34264/34735 by hand (a few dozen lines) plus GDAL_NODATA 42113.
- **CRS:** EPSG:4326 and EPSG:3857 by closed formula. Every other EPSG code through VL.PROJ's SharpProj (already a dependency since 55c7b16), reprojecting a coarse grid of vertices only (the deck.gl-raster mesh idea).
- **Drawing in VL.Globe:** the globe already draws every raster layer as a `Raster` pass of GlobeVector on each globe tile's grid ("an ancestor's image through a rectangle"). A GeoTIFF layer can be one more raster layer:
  - (a) For 4326/3857: upload the band(s) as one texture (R8G8B8A8 for RGB; R32F for one band) with the bounds. The fragment shader maps a lon/lat → texel and applies min/max + a ramp texture (1×256) + nodata → alpha. A change of ramp or range costs nothing.
  - (b) For other CRSs: warp on the CPU into Web Mercator tiles. This is simplest and matches the tile pipeline, but a change of range then needs re-colouring only if colouring happens before the warp. Keep values as float and colour on the GPU.
- **Nodes (to be designed with the user, vvvv-node-design skill):** e.g. `GeoTiff (File)` → a loaded raster value (Path only on the reader); `RasterLayer [Globe.Layers]` with `Value Range`, `Color Ramp`, `Nodata` override, `Opacity`, `Enabled`; a `Statistics` node (min/max, 2–98 % cut) as QGIS does. Band math (NDVI) can come later as OpenLayers' expressions do.
- **Size limit:** a whole-file texture works for files of up to ~8–16k px a side **[unverified: Stride/D3D11 max texture 16384]**. Larger files need overviews / tiling, which is the full path.

### Full path
- Overviews as zoom levels, internal tiles as tiles, loaded only for visible globe tiles (as the XYZ layers are now). This fits the existing fetch / disk-cache machinery.
- COG over HTTP: range requests. Either write a range-reading Stream for LibTiff.NET **[unverified feasibility]**, or take GDAL (`/vsicurl/`).
- Any CRS + all compressions (ZSTD, LERC, WebP, JXL): **MaxRev.Gdal** (MIT, ~45 MB native). Before choosing it, test in vvvv that its PROJ 9.9 and SharpProj's PROJ 9.5 can live in one process. Alternatively GDAL could serve as the CRS source only for rasters.
- Mesh reprojection for any CRS (deck.gl-raster); nodata/mask; float DEM → terrain (as maplibre-cog-protocol's `#dem`) as a later step.

Suggested order: (1) local 4326/3857 GeoTIFF, uint8 RGB + one float band with a ramp, LibTiff.NET; (2) any EPSG through SharpProj mesh; (3) overviews/tiling for large files; (4) COG over HTTP; (5) decide on GDAL only if ZSTD/LERC/WebP files or odd CRSs turn up in practice.
