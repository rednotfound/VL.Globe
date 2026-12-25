using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Features;
using Stride.Core.Mathematics;
using VL.Core.Import;

namespace VL.Globe;

// Style by value (docs/DESIGN-GIS-1.md section 5, decided by the user 2026-12-23: StyleByValue, StyleByCategory and
// height by value). The four kinds every library has (the survey, 2.3): a continuous ramp (MapLibre `interpolate`,
// ArcGIS's color variable, QGIS Graduated), categories with a fallback (MapLibre `match`, ArcGIS UniqueValueRenderer's
// defaultSymbol, QGIS Categorized), and size by value - here a polygon's height (MapLibre fill-extrusion with
// ["get", ...], deck.gl's getElevation x elevationScale).
//
// Each is a style for FeatureLayer's Style pin: one type, GlobeStyle (inside, a GlobeVectorStyle), whose look may depend on the feature. The
// looks are computed on the CPU by FeatureLayer and drawn by the GPU path every vector layer takes (GeometryStyle).
//
// Process nodes for their identity, as VL.Mapsui's: the layer rebuilds when its style changes, and a new style object
// every frame would rebuild it every frame. Inputs are compared by content - VectorStyle is a static node making a new,
// equal record every frame, and a Colors spread may be rebuilt every frame with the same colours.

/// <summary>How StyleByValue spreads values between Min and Max.</summary>
public enum ValueScale
{
    /// <summary>In proportion to the value.</summary>
    Linear,
    /// <summary>In proportion to its square root: a point's area grows with the value.</summary>
    Sqrt,
    /// <summary>In proportion to its logarithm: each tenfold step the same; Min and Max above 0.</summary>
    Log,
}

/// <summary>Colours features by a numeric attribute, as in a choropleth: Min Style at Min, Max Style at Max.</summary>
/// <remarks>
/// For FeatureLayer's Style. Colors, two or more, replace the fill with a ramp evenly spaced from Min to Max.
/// Breaks, from Classify, colour by classes instead: one of Colors per class. A feature whose attribute is missing or
/// not a number is not drawn, and FeatureLayer's Error Message counts it.
/// </remarks>
// Shaped as VL.Mapsui's StyleByValue (same pins, same order, Result), so a patch moves between the 2D map and the
// globe. What interpolates: fill, line colour and line width, straight per channel as MapLibre's `interpolate` in
// rgb and Mapsui's GradientTheme; outside [Min, Max] the end styles (clamped, as both). One difference, a default:
// with no style and no colours wired Mapsui's draws nothing, this one a ramp - ColorBrewer's YlOrRd (5 classes, its
// two ends #ffffb2 and #bd0026), so a node dropped in shows what it does (the skill's section 5).
[ProcessNode(Name = "StyleByValue", Category = "Globe.Styles")]
public sealed class GlobeStyleByValueNode
{
    static readonly Color4[] DefaultRamp = { Hex(0xffffb2), Hex(0xfecc5c), Hex(0xfd8d3c), Hex(0xf03b20), Hex(0xbd0026) };

    GlobeStyle? _style;
    (string, double, double, GlobeStyle?, GlobeStyle?, ValueScale) _key;
    Color4[] _colors = Array.Empty<Color4>();
    double[] _breaks = Array.Empty<double>();

    /// <summary>How many times the style was built: it should reach 1 and stay there.</summary>
    internal int StylesBuilt { get; private set; }

    /// <param name="attribute">The name of the numeric attribute to read.</param>
    /// <param name="min">The value drawn with Min Style. Lower values are drawn the same.</param>
    /// <param name="max">The value drawn with Max Style. Higher values are drawn the same.</param>
    /// <param name="minStyle">The style at Min. With neither style connected, a yellow-to-red ramp.</param>
    /// <param name="maxStyle">The style at Max.</param>
    /// <param name="colors">Fill colours from Min to Max, evenly spaced. Fewer than two: the fill blends between the two styles.</param>
    /// <param name="scale">How values between Min and Max are spread: Sqrt sizes points by area, Log suits values over many orders of magnitude.</param>
    /// <param name="breaks">Class breaks from Classify: one colour per class, Min and Max not used. Unconnected: a smooth ramp.</param>
    /// <returns>A style for FeatureLayer.</returns>
    public GlobeStyle Update(string attribute = "", double min = 0, double max = 1, GlobeStyle? minStyle = null, GlobeStyle? maxStyle = null,
        IEnumerable<Color4>? colors = null, ValueScale scale = ValueScale.Linear, IEnumerable<double>? breaks = null)
    {
        var ramp = colors?.ToArray() ?? Array.Empty<Color4>();
        var steps = breaks?.ToArray() ?? Array.Empty<double>();
        var key = (attribute ?? "", min, max, minStyle, maxStyle, scale);
        if (_style is not null && key.Equals(_key) && ramp.AsSpan().SequenceEqual(_colors) && steps.AsSpan().SequenceEqual(_breaks)) return _style;
        _key = key; _colors = ramp; _breaks = steps;
        StylesBuilt++;

        var lo = GlobeStyle.Resolve(minStyle ?? maxStyle);
        var hi = GlobeStyle.Resolve(maxStyle ?? minStyle);
        // points as markers when either end is one: fill, outline and size between the two (the size by value: a
        // proportional symbol)
        var mlo = lo.Marker ?? hi.Marker;
        var mhi = hi.Marker ?? mlo;
        // ... or as icons when either end is one: the size between the two, the picture Low's (the user, 2026-12-25)
        var ilo = lo.Icon ?? hi.Icon;
        var ihi = hi.Icon ?? ilo;
        bool unstyled = minStyle is null && maxStyle is null;
        // classes: breaks in non-decreasing order, two or more (Classify's; MapLibre's `step`), one colour each - Colors when
        // there is one per class, else evenly from Colors, else YlOrRd in ColorBrewer's own colours for that many classes
        var classBreaks = steps.Length >= 2 && steps.All(double.IsFinite) && IsAscending(steps) ? steps : null;
        int classCount = classBreaks is null ? 0 : classBreaks.Length - 1;
        var classFills = classBreaks is null ? null
            : ramp.Length == classCount ? ramp
            : ramp.Length >= 2 ? Enumerable.Range(0, classCount).Select(i => StyleValues.Ramp(ramp, classCount == 1 ? 0 : (double)i / (classCount - 1))).ToArray()
            : unstyled ? GlobeStyleNodes.Colors(PaletteScheme.YlOrRd, classCount)
            : null;
        var fills = ramp.Length >= 2 ? ramp : unstyled ? DefaultRamp : null;
        string name = attribute ?? "";
        // Log over a range reaching 0 or below cannot be drawn: said, and drawn straight
        bool logOk = scale != ValueScale.Log || classBreaks is not null || min > 0 && max > 0;
        Func<double, double> axis = scale switch
        {
            ValueScale.Sqrt => v => Math.Sign(v) * Math.Sqrt(Math.Abs(v)),
            ValueScale.Log when logOk => Math.Log10,
            _ => v => v,
        };
        string note = lo.ByGeometry is not null || hi.ByGeometry is not null ? "StyleByValue: a StyleByGeometry cannot be interpolated"
            : !logOk ? "StyleByValue: Log needs Min and Max above 0" : "";
        return _style = GlobeVectorStyle.Default with
        {
            // the lines' dashes, ends and corners from the style wired (its colours are the ramp's ends)
            LineDash = lo.LineDash, LineCap = lo.LineCap, LineJoin = lo.LineJoin, Marker = mlo, Icon = ilo,
            Needs = scale == ValueScale.Log && logOk && classBreaks is null ? $"no number above 0 in '{name}'" : $"no number in '{name}'",
            // two StyleByGeometry cannot be blended (the answers of 2026-12-25): StyleByValue goes into one of its pins
            Note = note,
            ByFeature = f =>
            {
                if (StyleValues.Number(f, name) is not { } v) return null;
                double t;
                if (classBreaks is not null)
                {
                    int c = Classification.ClassOf(classBreaks, v);
                    t = classCount == 1 ? 0 : (double)c / (classCount - 1);
                    if (classFills is not null) return Classed(lo, hi, mlo, mhi, ilo, ihi, f, classFills[c], t, unstyled);
                }
                else
                {
                    if (scale == ValueScale.Log && logOk && v <= 0) return null;
                    double a = axis(min), z = axis(max), x = axis(v);
                    t = z == a ? (x >= z ? 1 : 0) : Math.Clamp((x - a) / (z - a), 0, 1);
                }
                if (ilo is not null && ihi is not null && f.Geometry is NetTopologySuite.Geometries.IPuntal)
                    return new FeatureLook(lo.FillColor, lo.LineColor, lo.LineWidth, Size: ilo.Size + (ihi.Size - ilo.Size) * (float)t);
                if (mlo is not null && mhi is not null && f.Geometry is NetTopologySuite.Geometries.IPuntal)
                    return new FeatureLook(fills is not null ? StyleValues.Ramp(fills, t) : Color4.Lerp(mlo.FillColor, mhi.FillColor, (float)t),
                        Color4.Lerp(mlo.OutlineColor, mhi.OutlineColor, (float)t),
                        mlo.OutlineWidth + (mhi.OutlineWidth - mlo.OutlineWidth) * (float)t,
                        Size: mlo.Size + (mhi.Size - mlo.Size) * (float)t);
                var fill = fills is not null ? StyleValues.Ramp(fills, t) : Color4.Lerp(lo.FillColor, hi.FillColor, (float)t);
                // with no style wired the outline is the fill's colour: the default style's red around a blue square
                // read as a highlight (seen offscreen, StyleByValueDrawFacts, 2026-12-23)
                return new FeatureLook(fill,
                    unstyled ? fill : Color4.Lerp(lo.LineColor, hi.LineColor, (float)t),
                    lo.LineWidth + (hi.LineWidth - lo.LineWidth) * (float)t);
            },
        };
    }

    static bool IsAscending(double[] b)
    {
        // non-decreasing, as Classify gives them: a last class of one repeated value ends on its own start ([1, 2, 2])
        for (int i = 1; i < b.Length; i++) if (b[i] < b[i - 1]) return false;
        return true;
    }

    // a feature's look in its class: the class's colour as the fill (of a marker too), the rest between the two styles
    // at the class's place, as the smooth ramp does
    static FeatureLook Classed(GlobeVectorStyle lo, GlobeVectorStyle hi, GlobeMarkerStyle? mlo, GlobeMarkerStyle? mhi, GlobeIconStyle? ilo, GlobeIconStyle? ihi,
        IFeature f, Color4 fill, double t, bool unstyled)
    {
        float ft = (float)t;
        if (ilo is not null && ihi is not null && f.Geometry is NetTopologySuite.Geometries.IPuntal)
            return new FeatureLook(lo.FillColor, lo.LineColor, lo.LineWidth, Size: ilo.Size + (ihi.Size - ilo.Size) * ft);
        if (mlo is not null && mhi is not null && f.Geometry is NetTopologySuite.Geometries.IPuntal)
            return new FeatureLook(fill, Color4.Lerp(mlo.OutlineColor, mhi.OutlineColor, ft),
                mlo.OutlineWidth + (mhi.OutlineWidth - mlo.OutlineWidth) * ft, Size: mlo.Size + (mhi.Size - mlo.Size) * ft);
        return new FeatureLook(fill, unstyled ? fill : Color4.Lerp(lo.LineColor, hi.LineColor, ft), lo.LineWidth + (hi.LineWidth - lo.LineWidth) * ft);
    }

    internal static Color4 Hex(int rgb) => new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1);
}

/// <summary>Colours features by a category: each of Values in the colour at the same index of Colors.</summary>
/// <remarks>
/// For FeatureLayer's Style. Style gives the lines, and the fill of features whose value is not in Values.
/// Values are compared as text: a number 3 matches "3".
/// </remarks>
// MapLibre `match` (the last argument the fallback), ArcGIS UniqueValueRenderer (defaultSymbol), QGIS Categorized,
// deck.gl colorCategories (othersColor). The fallback is Style's fill, not a pin of its own: every library has one,
// and Style is already the place the rest of the look comes from. A missing attribute is "not in Values" (MapLibre's
// match on a null input returns the fallback), so every feature is drawn. Values and Colors pair up as ForEach's
// spreads do: the shorter decides (the skill's section 4). With no Colors, Tableau 10 (d3's schemeTableau10).
// VL.Mapsui has no such node yet: it is to get the same one (DESIGN-GIS-1 section 5).
[ProcessNode(Name = "StyleByCategory", Category = "Globe.Styles")]
public sealed class GlobeStyleByCategoryNode
{
    static readonly Color4[] Tableau10 =
    {
        GlobeStyleByValueNode.Hex(0x4e79a7), GlobeStyleByValueNode.Hex(0xf28e2c), GlobeStyleByValueNode.Hex(0xe15759), GlobeStyleByValueNode.Hex(0x76b7b2),
        GlobeStyleByValueNode.Hex(0x59a14f), GlobeStyleByValueNode.Hex(0xedc949), GlobeStyleByValueNode.Hex(0xaf7aa1), GlobeStyleByValueNode.Hex(0xff9da7),
        GlobeStyleByValueNode.Hex(0x9c755f), GlobeStyleByValueNode.Hex(0xbab0ab),
    };

    GlobeStyle? _style;
    (string, GlobeStyle?) _key;
    string[] _values = Array.Empty<string>();
    Color4[] _colors = Array.Empty<Color4>();

    /// <summary>How many times the style was built: it should reach 1 and stay there.</summary>
    internal int StylesBuilt { get; private set; }

    /// <param name="attribute">The name of the attribute to read.</param>
    /// <param name="values">The categories, as text.</param>
    /// <param name="colors">The fill colour of each of Values. Unconnected: ten distinct colours, repeated.</param>
    /// <param name="style">Lines, and the fill of every other feature. Unconnected gives a default style.</param>
    /// <returns>A style for FeatureLayer.</returns>
    public GlobeStyle Update(string attribute = "", IEnumerable<string>? values = null, IEnumerable<Color4>? colors = null, GlobeStyle? style = null)
    {
        var vs = values?.Select(v => v ?? "").ToArray() ?? Array.Empty<string>();
        var cs = colors?.ToArray() ?? Array.Empty<Color4>();
        var key = (attribute ?? "", style);
        if (_style is not null && key.Equals(_key) && vs.AsSpan().SequenceEqual(_values) && cs.AsSpan().SequenceEqual(_colors)) return _style;
        _key = key; _values = vs; _colors = cs;
        StylesBuilt++;

        var basis = GlobeStyle.Resolve(style);
        var fills = new Dictionary<string, Color4>(StringComparer.Ordinal);
        int n = cs.Length > 0 ? Math.Min(vs.Length, cs.Length) : vs.Length;
        for (int i = 0; i < n; i++) fills.TryAdd(vs[i], cs.Length > 0 ? cs[i] : Tableau10[i % Tableau10.Length]);
        string name = attribute ?? "";
        return _style = basis with
        {
            // a point drawn as a marker takes the category's colour as its fill, the rest from the marker
            ByFeature = basis.ByGeometry is null
                ? f => basis.PlainLook(f.Geometry) with
                {
                    Fill = StyleValues.Text(f, name) is { } v && fills.TryGetValue(v, out var c) ? c : basis.PlainLook(f.Geometry).Fill,
                }
                // over a StyleByGeometry: each kind's own look, its fill by the category (an unstyled kind is not drawn)
                : f => basis.LookOf(f) is { } look
                    ? look with { Fill = StyleValues.Text(f, name) is { } v && fills.TryGetValue(v, out var c) ? c : look.Fill }
                    : null,
        };
    }
}

/// <summary>Raises polygons to a height read from an attribute: the attribute's value times Scale, in metres.</summary>
/// <remarks>
/// Between a style and FeatureLayer: put a VectorStyle, StyleByValue or StyleByCategory in, Output into FeatureLayer's Style.
/// Fills are drawn opaque, faded by the layer's Opacity. A polygon whose attribute is missing or not a number is not drawn.
/// </remarks>
// MapLibre's fill-extrusion with ["get", ...] (OpenFreeMap's buildings: render_height), deck.gl's getElevation x
// elevationScale, ArcGIS's extrusion by a size variable. A node of its own rather than a pin of each style, so every
// style can stand up (ArcGIS: a visual variable combines with any renderer - colour by one attribute, height by
// another). Drawn by the GPU's building path, its light (Environment) and its shadows.
[ProcessNode(Name = "Extrusion", Category = "Globe.Styles")]
public sealed class GlobeExtrusionNode
{
    GlobeStyle? _style;
    (GlobeStyle?, string, double) _key;

    /// <summary>How many times the style was built: it should reach 1 and stay there.</summary>
    internal int StylesBuilt { get; private set; }

    /// <param name="input">The style whose colours are raised. Unconnected gives a default style.</param>
    /// <param name="attribute">The name of the numeric attribute that gives the height.</param>
    /// <param name="scale">Metres for one unit of the attribute: 1 for heights in metres, 3 for storeys.</param>
    [return: Pin(Name = "Output")]
    public GlobeStyle Update(GlobeStyle? input = null, string attribute = "", double scale = 1)
    {
        var key = (input, attribute ?? "", scale);
        if (_style is not null && key.Equals(_key)) return _style;
        _key = key;
        StylesBuilt++;
        var basis = GlobeStyle.Resolve(input);
        string name = attribute ?? "";
        var needs = $"no number in '{name}'";
        return _style = basis with
        {
            Height = f => StyleValues.Number(f, name) is { } v ? Math.Max(0, v * scale) : null,
            Needs = basis.Needs.Length == 0 || basis.Needs == needs ? needs : basis.Needs + " or " + needs,
        };
    }
}

// Reading attributes as the styles need them.
internal static class StyleValues
{
    /// <summary>The attribute as a number: a numeric value, or text that reads as one (invariant, as a GeoJSON file means it); else null.</summary>
    // VL.Mapsui's rule: a numeric string counts, a missing or non-numeric attribute is no number (never 0)
    public static double? Number(IFeature f, string name)
    {
        var a = f.Attributes;
        if (a is null || name.Length == 0 || !a.Exists(name)) return null;
        double v;
        switch (a[name])
        {
            case null: return null;
            case string s: if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return null; break;
            case bool: return null;
            case IConvertible c:
                try { v = c.ToDouble(CultureInfo.InvariantCulture); } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
                break;
            default: return null;
        }
        return double.IsFinite(v) ? v : null;
    }

    /// <summary>The attribute as text, numbers written invariant ("3", "2.5"); null when missing.</summary>
    public static string? Text(IFeature f, string name)
    {
        var a = f.Attributes;
        if (a is null || name.Length == 0 || !a.Exists(name)) return null;
        return a[name] switch
        {
            null => null,
            string s => s,
            IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
            var o => o.ToString(),
        };
    }

    /// <summary>The colour at <paramref name="t"/> (0..1) of colours evenly spaced from 0 to 1.</summary>
    public static Color4 Ramp(IReadOnlyList<Color4> colors, double t)
    {
        double at = Math.Clamp(t, 0, 1) * (colors.Count - 1);
        int i = Math.Min((int)Math.Floor(at), colors.Count - 2);
        return Color4.Lerp(colors[i], colors[i + 1], (float)(at - i));
    }
}
