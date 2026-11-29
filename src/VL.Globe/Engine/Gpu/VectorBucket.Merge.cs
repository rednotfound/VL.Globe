using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.OverlayNG;

namespace VL.Globe.Engine.Gpu;

// Buildings of one height that overlap are one building (2026-11-29, the user: flickering dark patches in Hong Kong).
// OSM draws many buildings as parts that overlap - a block as several polygons, one roof's height - and OpenMapTiles
// merges buildings of one height into multipolygons whose parts overlap. Their roofs lay in one plane, and their walls
// stood inside each other; translucent (Liberty's 0.8), wherever the two depths came out a float's rounding apart a
// pixel was blended twice, darker - a different set of pixels each frame. In one tile of Sheung Wan: 81 pairs
// (BuildingOverlapProbe). A layer's buildings of one base, height and colour are united before they are built: one
// roof, and no wall left inside it; each polygon of the union is a building of its own (its centroid, its ground).
//
// Translucent layers only (the same night): opaque, two coplanar roofs or walls of one colour and height draw the same
// pixels whichever wins, and the union cost the workers 0.2-5 GB of garbage a tile (NTS's old overlay, Envelopes by the
// million; AllocationProbe, VLGLOBE_PROBE_TILES=hk): the user's frames stalled while buildings loaded. OverlayNG now.
internal static partial class VectorBucketBuilder
{
    /// <summary>A building to extrude: its footprint (in the features' world units), its colour, its height range.</summary>
    internal readonly record struct Building(StyleFeature Feature, uint Color, double Height, double Floor);

    sealed partial class Builder
    {
        /// <summary>An extrusion layer's buildings: the features its filter keeps, those of one height range and colour united.</summary>
        List<Building> Buildings(GpuStyleLayer layer, FeatureTable features, StyleContext ctx)
        {
            var l = layer.Layer;
            var groups = new Dictionary<(uint, long, long), List<StyleFeature>>();
            var opaque = new List<Building>();
            foreach (var f in features)
            {
                if (f.Kind != StyleFeature.Shape.Polygon) continue;
                ctx.Use(f);
                if (l.Filter is { } filter && !Expression.FilterFeature(filter, ctx, l.Id)) continue;
                double opacity = layer.OpacityPerFeature ? Expression.Number(layer.Opacity, ctx, 1) : 1;
                var color = layer.ColorPerFeature ? Expression.Color(layer.Color, ctx, StyleColor.Black) : new StyleColor(1, 1, 1, 1);
                double height = Math.Max(0, Expression.Number(layer.Height, ctx, 0));
                double floor = Math.Clamp(Expression.Number(layer.Base, ctx, 0), 0, height);
                var colour = color.WithOpacity(opacity);
                if (colour.A >= 1) { opaque.Add(new Building(features.Get(f.Index), Pack(colour), height, floor)); continue; }
                var key = (Pack(colour), (long)Math.Round(floor * 100), (long)Math.Round(height * 100));
                (groups.TryGetValue(key, out var g) ? g : groups[key] = new()).Add(features.Get(f.Index));
            }
            var buildings = opaque;
            foreach (var ((color, floor100, height100), group) in groups)
            {
                double floor = floor100 / 100.0, height = height100 / 100.0;
                foreach (var f in Unite(group)) buildings.Add(new Building(f, color, height, floor));
            }
            return buildings;
        }

        // the group's footprints united, each polygon of the union a feature; one alone as it is
        IEnumerable<StyleFeature> Unite(List<StyleFeature> group)
        {
            if (group.Count == 1 && group[0].Parts.Count <= 1) { yield return group[0]; yield break; }
            var polygons = new List<Geometry>();
            foreach (var f in group)
                foreach (var part in f.Parts)
                {
                    if (part.Count == 0) continue;
                    var shell = Ring(part[0]);
                    if (shell is null) continue;
                    var holes = new List<LinearRing>();
                    for (int r = 1; r < part.Count; r++) if (Ring(part[r]) is { } h) holes.Add(h);
                    var polygon = _factory.CreatePolygon(shell, holes.ToArray());
                    polygons.Add(polygon.IsValid ? polygon : polygon.Buffer(0));
                }
            Geometry? union = null;
            try { union = OverlayNGRobust.Union(_factory.BuildGeometry(polygons)); }
            catch (Exception e) when (e is TopologyException or ArgumentException or InvalidOperationException) { }
            if (union is null)
            {
                foreach (var f in group) yield return f;   // as they came: drawn as before
                yield break;
            }
            for (int i = 0; i < union.NumGeometries; i++)
            {
                if (union.GetGeometryN(i) is not Polygon p || p.IsEmpty) continue;
                var rings = new List<(double X, double Y)[]> { World(p.ExteriorRing) };
                foreach (var hole in p.InteriorRings) rings.Add(World(hole));
                var f = new StyleFeature { Kind = StyleFeature.Shape.Polygon, Index = -1 };
                f.SetParts(new[] { rings });
                yield return f;
            }

            // a ring in the features' world units from NTS, back from the tile's units (Ring made them so)
            (double X, double Y)[] World(LineString ring)
            {
                var cs = ring.Coordinates;
                var points = new (double X, double Y)[cs.Length];
                for (int i = 0; i < cs.Length; i++) points[i] = FromLocal(cs[i].X, cs[i].Y);
                return points;
            }
        }
    }
}
