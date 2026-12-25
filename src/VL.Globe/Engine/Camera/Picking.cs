using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;

namespace VL.Globe.Engine.Camera;

// ROADMAP 0.1 item 4, Pick (2026-11-23): what is under a point of the screen, VL.Mapsui's Pick on the
// globe. The cursor's ray meets the globe; the tolerance in pixels becomes metres at that point (the eye's
// distance times one pixel's angle); each geometry is moved into metres round that point (longitude
// scaled by its cosine - exact enough over a few pixels anywhere but the poles) and NTS says whether it
// contains the point or comes within the tolerance. The top layer first, the last feature of a layer first:
// what is drawn on top is what is picked.
internal static class Picking
{
    const double MetresPerDegreeLat = 110574.0, MetresPerDegreeLonAtEquator = 111319.49;

    /// <summary>What a pick found: the feature, the name of its layer (a style layer's id for vector tiles), and the place under the cursor.</summary>
    /// <remarks><see cref="Key"/> is the same while the same feature of the same layer is found: Pick rebuilds its outputs only when the keys change.</remarks>
    internal sealed record Found(NetTopologySuite.Features.Feature Feature, string Layer, double Longitude, double Latitude, object? Key = null);

    /// <summary>
    /// The topmost feature within <paramref name="tolerancePx"/> of the screen point, in the Input's order: shapes
    /// (FeatureLayer, Geometry) and what VectorTiles layers draw (ROADMAP 6d); null if none, or past the globe.
    /// </summary>
    public static Found? Pick(GlobeView view, GlobeLayer? input, double px, double py, double tolerancePx, VectorPicker? vectors = null)
        => PickAll(view, input, px, py, tolerancePx, vectors).FirstOrDefault();

    /// <summary>
    /// Every feature within <paramref name="tolerancePx"/> of the screen point, topmost first: the Input's layers from
    /// the top, in each the last drawn first; empty if none, or past the globe.
    /// </summary>
    // issue #1 (2026-12-23), as VL.Mapsui's Features / Layers
    public static List<Found> PickAll(GlobeView view, GlobeLayer? input, double px, double py, double tolerancePx, VectorPicker? vectors = null)
    {
        var all = new List<Found>();
        if (input is null) return all;
        // on the ground: the terrain's when there is one (GlobeView.PickGround), the sphere's else
        if (view.PickGround(view.CameraDirectionFromProjection(px, py)) is not { } ground) return all;
        var (dir, groundHeight) = ground;
        double lat = Math.Asin(Math.Clamp(dir.Y, -1, 1)) * 180 / Math.PI;
        double lon = Math.Atan2(dir.X, dir.Z) * 180 / Math.PI;
        var (eye, _, _) = view.Pose();
        double distance = (dir * (view.Radius * (1 + groundHeight / GlobeCoordinates.EarthRadius)) - eye).Length / view.Radius * GlobeCoordinates.EarthRadius;
        double metresPerPixel = distance * 2 * Math.Tan(view.FovY / 2) / Math.Max(1, view.Height_px);
        double tolerance = Math.Max(0, tolerancePx) * metresPerPixel;
        var leaves = input.Leaves().Where(l => l.Raster is null).ToList();
        VectorPicker.Query? query = null;
        for (int li = leaves.Count - 1; li >= 0; li--)
        {
            var layer = leaves[li];
            if (layer.Vector is { } service)
            {
                if (vectors is null || service.Document is not { } style) continue;
                // the eye straight above which point, how high; the zoom drawn at the cursor (MapLibre's, 512-px tiles)
                query ??= new VectorPicker.Query(lon, lat,
                    Math.Atan2(eye.X, eye.Z) * 180 / Math.PI, Math.Asin(Math.Clamp(eye.Y / eye.Length, -1, 1)) * 180 / Math.PI,
                    // the eye's height above the ground there: the buildings stand on it (VectorPicker.PickExtrusion)
                    (eye.Length / view.Radius - 1) * GlobeCoordinates.EarthRadius - groundHeight, metresPerPixel, Math.Max(0, tolerancePx),
                    GlobeView.ZoomOf(metresPerPixel, lat) - 1);
                foreach (var hit in vectors.PickAll(style, query.Value))
                    all.Add(new Found(VectorPicker.ToFeature(hit), hit.LayerId, lon, lat, (layer, hit.LayerId, hit.Key)));
                continue;
            }
            foreach (var index in PickIn(layer, lon, lat, tolerance))
                all.Add(new Found(layer.Features is { } features && index < features.Count
                    ? AsFeature(features[index])
                    : new NetTopologySuite.Features.Feature(layer.Geometries[index], new NetTopologySuite.Features.AttributesTable()), layer.Name, lon, lat, (layer, index)));
        }
        return all;
    }

    // FeatureLayer takes any IFeature; what was given is handed back when it is a Feature (the same
    // instance), anything else copied into one (its geometry, attributes and bbox)
    static NetTopologySuite.Features.Feature AsFeature(NetTopologySuite.Features.IFeature f) => f as NetTopologySuite.Features.Feature
        ?? new NetTopologySuite.Features.Feature(f.Geometry, f.Attributes ?? new NetTopologySuite.Features.AttributesTable()) { BoundingBox = f.BoundingBox };

    /// <summary>The topmost geometry within <paramref name="toleranceMetres"/> of a place.</summary>
    public static (GlobeLayer layer, int index)? Pick(GlobeLayer input, double longitude, double latitude, double toleranceMetres)
    {
        var leaves = input.Leaves().Where(l => l.Raster is null && l.Vector is null).ToList();
        for (int li = leaves.Count - 1; li >= 0; li--)
            foreach (var i in PickIn(leaves[li], longitude, latitude, toleranceMetres)) return (leaves[li], i);
        return null;
    }

    // one shape layer: every geometry hit, its last first (drawn on top)
    static IEnumerable<int> PickIn(GlobeLayer layer, double longitude, double latitude, double toleranceMetres)
    {
        double kx = MetresPerDegreeLonAtEquator * Math.Cos(latitude * Math.PI / 180), ky = MetresPerDegreeLat;
        var toLocal = AffineTransformation.TranslationInstance(-longitude, -latitude).Scale(kx, ky);
        var here = new GeometryFactory().CreatePoint(new Coordinate(0, 0));
        for (int i = layer.Geometries.Count - 1; i >= 0; i--)
        {
            var g = layer.Geometries[i];
            var env = g.EnvelopeInternal;
            // a cheap reject before the copy: the envelope, widened by the tolerance in degrees
            double dLon = toleranceMetres / Math.Max(1, kx), dLat = toleranceMetres / ky;
            if (longitude < env.MinX - dLon || longitude > env.MaxX + dLon || latitude < env.MinY - dLat || latitude > env.MaxY + dLat) continue;
            var local = toLocal.Transform(g);
            // a polygon only when the point is inside it, as MapLibre's fill layer (fill_style_layer.ts: queryRadius is
            // fill-translate alone, polygonIntersectsMultiPolygon with no buffer) and as VectorPicker's "fill"; the
            // tolerance is for lines and points. With it, two countries near their border were both hit, and a
            // highlight wired to Pick changed twice crossing it (2026-12-25)
            if (local is IPolygonal ? local.Contains(here) : local.IsWithinDistance(here, toleranceMetres)) yield return i;
        }
    }

    /// <summary>Meridians and parallels every <paramref name="spacing"/> degrees, as lines with a point each degree (they follow the sphere when draped).</summary>
    public static List<Geometry> Graticule(double spacing)
    {
        var f = new GeometryFactory();
        var lines = new List<Geometry>();
        if (!(spacing > 0)) return lines;
        spacing = Math.Max(spacing, 0.01);
        const double MaxLat = 85.0511;   // the Web Mercator tiles' edge: lines are draped into them
        for (double lon = -180; lon < 180 - 1e-9; lon += spacing)
        {
            var pts = new List<Coordinate>();
            for (double lat = -MaxLat; lat < MaxLat; lat += Math.Min(1, spacing)) pts.Add(new Coordinate(lon, lat));
            pts.Add(new Coordinate(lon, MaxLat));
            lines.Add(f.CreateLineString(pts.ToArray()));
        }
        for (double lat = 0; lat <= MaxLat; lat += spacing)
            foreach (var l in lat == 0 ? new[] { 0.0 } : new[] { lat, -lat })
            {
                var pts = new List<Coordinate>();
                for (double lon = -180; lon < 180; lon += Math.Min(1, spacing)) pts.Add(new Coordinate(lon, l));
                pts.Add(new Coordinate(180, l));
                lines.Add(f.CreateLineString(pts.ToArray()));
            }
        return lines;
    }
}
