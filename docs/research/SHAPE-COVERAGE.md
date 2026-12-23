# VL.Globe shape layers: NTS geometry coverage (Explore audit, 2026-12-23)
- Path: GlobeLayers (drop null/empty) -> GeometryStyle.Json (X,Y only; fill=Polygon, line=not Point, circle=Point) -> MapStyleDocument.Pos (lon linear, lat MercatorY clamp 85.05) -> TileClip -> VectorBucket (ear-clip <=128 pts one ring else NTS PolygonTriangulator; throw = skipped silently, VectorBucket.cs:772-797).
- Points: circles only (radius 2*LineWidth, line colour). No icon/label/size. No symbol layer for shapes though Engine/Symbols exists.
- Untested: MultiPoint, LinearRing (line only), MultiLineString, MultiPolygon, holes, GeometryCollection, Z/M (dropped; Signature hashes X,Y only), invalid polygons (no MakeValid, silent skip), antimeridian (no split), poles (wrong fill), continent polygons (straight in Mercator), >85.05 clamped, SRID never read (3857/UTM read as degrees, no warning; Mapsui checks SRID), scale (whole GeoJSON rebuilt; Signature walks every coord each frame; TileClip no bounds pre-check).
- Likely crash: empty Point inside a non-empty collection/MultiPoint -> p.Coordinate null (GeometryStyle.cs:85,104). Not run.
- 3D: only fill-extrusion via FeatureLayer + Extrusion; outlines dropped when extruded.
- Mapsui has, Globe lacks: LabelStyle, SymbolStyle (+point size), ImageSymbolStyle, StyleByGeometry, SRID handling (GeometryLayerNode.cs:44,123-126,156-185).
- Docs: ROADMAP 207-226 plans SymbolStyle/LabelStyle (not built); ROADMAP 252-259 out of date (shapes are GPU now). NOTES.md: nothing on shape limits.
