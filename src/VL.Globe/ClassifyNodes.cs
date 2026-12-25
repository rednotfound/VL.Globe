using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Features;
using Stride.Core.Mathematics;
using VL.Core;
using VL.Core.Import;
using VL.Lib.Collections;

namespace VL.Globe;

// Classification (docs/DESIGN-DATAVIZ.md section 5a, decided by the user 2026-12-25; the survey in
// docs/research/HIGHLIGHT-CLASSIFY.md). Classify finds class breaks in numbers, StyleByValue's Breaks pin colours by
// them, Palette gives the colours. The breaks are k+1 numbers from the smallest value to the largest; a value v is in
// class i when Breaks[i] <= v < Breaks[i+1], the last class holding the largest value too - MapLibre's `step` reads
// them so.

/// <summary>How Classify divides values into classes.</summary>
public enum ClassifyMethod
{
    /// <summary>As many values in each class (QGIS's Equal Count).</summary>
    Quantile,
    /// <summary>Classes as tight as the values allow (Jenks's natural breaks, computed exactly by Ckmeans).</summary>
    NaturalBreaks,
    /// <summary>Classes of the same width between the smallest and the largest value.</summary>
    EqualInterval,
    /// <summary>Classes of the same width on a logarithmic axis; only values above 0.</summary>
    Logarithmic,
}

/// <summary>The breaks of a classification and what was left out; the numeric core, free of the globe's types.</summary>
internal sealed record Classification(double[] Breaks, int[] Counts, string[] Labels, string Error)
{
    public static readonly Classification None = new(Array.Empty<double>(), Array.Empty<int>(), Array.Empty<string>(), "no values");

    public static Classification Of(IEnumerable<double> values, ClassifyMethod method, int classes)
    {
        var all = values.ToArray();
        var finite = all.Where(double.IsFinite).ToList();
        var notes = new List<string>();
        if (finite.Count < all.Length) notes.Add($"{all.Length - finite.Count} of {all.Length} not a number: left out");
        if (method == ClassifyMethod.Logarithmic)
        {
            int before = finite.Count;
            finite.RemoveAll(v => v <= 0);
            if (finite.Count < before) notes.Add($"{before - finite.Count} of {all.Length} not above 0: left out of Logarithmic");
        }
        if (finite.Count == 0) return None with { Error = string.Join("; ", notes.Prepend("no values")) };
        var sorted = finite.ToArray();
        Array.Sort(sorted);
        int k = Math.Max(1, classes);
        // natural breaks cannot make more clusters than there are different values; the other methods cut by place or
        // width and may leave a class empty, as QGIS does
        int distinct = DistinctSorted(sorted);
        if (method == ClassifyMethod.NaturalBreaks && distinct < k) { notes.Add($"{distinct} of {k} classes: only {distinct} different values"); k = distinct; }

        double[] breaks = method switch
        {
            ClassifyMethod.Quantile => Quantile(sorted, k),
            ClassifyMethod.NaturalBreaks => Natural(sorted, k),
            ClassifyMethod.EqualInterval => Equal(sorted[0], sorted[^1], k, v => v, v => v),
            ClassifyMethod.Logarithmic => Equal(sorted[0], sorted[^1], k, Math.Log10, v => Math.Pow(10, v)),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
        // an inner break repeated (quantiles in repeated values) would make a class that holds nothing: merged. The
        // largest value always ends the list, even when the last class is that one value alone ([2, 2] holds the 2s)
        var merged = new List<double> { breaks[0] };
        for (int i = 1; i < breaks.Length - 1; i++)
            if (breaks[i] > merged[^1]) merged.Add(breaks[i]);
        merged.Add(breaks[^1]);
        if (method == ClassifyMethod.Quantile && merged.Count - 1 < k) notes.Add($"{merged.Count - 1} of {k} classes: the rest would hold no values");
        var b = merged.ToArray();
        var counts = new int[b.Length - 1];
        foreach (var v in sorted) counts[ClassOf(b, v)]++;
        var labels = new string[counts.Length];
        for (int i = 0; i < labels.Length; i++) labels[i] = $"{Format(b[i])} – {Format(b[i + 1])}";
        return new Classification(b, counts, labels, string.Join("; ", notes));
    }

    /// <summary>The class of a value: the last break at or below it, the largest value in the last class.</summary>
    public static int ClassOf(IReadOnlyList<double> breaks, double v)
    {
        int last = breaks.Count - 2;
        for (int i = last; i > 0; i--) if (v >= breaks[i]) return i;
        return 0;
    }

    static int DistinctSorted(double[] s)
    {
        int n = 1;
        for (int i = 1; i < s.Length; i++) if (s[i] != s[i - 1]) n++;
        return n;
    }

    // R's type 7 (linear between the order statistics at (n-1)p), as QGIS, d3.quantileSorted, simple-statistics and
    // numpy's default - the survey section 2; MathNet's default (type 8) would give other breaks.
    static double[] Quantile(double[] s, int k)
    {
        var b = new double[k + 1];
        b[0] = s[0]; b[k] = s[^1];
        for (int i = 1; i < k; i++)
        {
            double h = (s.Length - 1) * (double)i / k;
            int lo = (int)Math.Floor(h);
            b[i] = s[lo] + (h - lo) * (s[Math.Min(lo + 1, s.Length - 1)] - s[lo]);
        }
        return b;
    }

    static double[] Equal(double min, double max, int k, Func<double, double> to, Func<double, double> from)
    {
        var b = new double[k + 1];
        double a = to(min), z = to(max);
        for (int i = 0; i <= k; i++) b[i] = i == 0 ? min : i == k ? max : from(a + (z - a) * i / k);
        return b;
    }

    // Natural breaks: the classes as clusters of least squared deviation, exact - Ckmeans (Wang and Song 2011), ported
    // from simple-statistics' ckmeans.js (ISC), which finds the same optimum as Fisher-Jenks in O(k n log n). A break
    // is the smallest value of its cluster, so that Breaks[i] <= v < Breaks[i+1] is exactly cluster i.
    static double[] Natural(double[] s, int k)
    {
        if (k == 1) return new[] { s[0], s[^1] };
        var clusters = Ckmeans(s, k);
        var b = new double[clusters.Length + 1];
        b[0] = s[0];
        for (int i = 1; i < clusters.Length; i++) b[i] = s[clusters[i]];
        b[^1] = s[^1];
        return b;
    }

    /// <summary>The index in the sorted values where each of the k clusters starts.</summary>
    internal static int[] Ckmeans(double[] sorted, int k)
    {
        int n = sorted.Length;
        var matrix = new double[k][];
        var back = new int[k][];
        for (int c = 0; c < k; c++) { matrix[c] = new double[n]; back[c] = new int[n]; }
        // sums of values shifted by the median, for a stable variance
        double shift = sorted[n / 2];
        var sumX = new double[n];
        var sumXsq = new double[n];
        for (int i = 0; i < n; i++)
        {
            double v = sorted[i] - shift;
            sumX[i] = i == 0 ? v : sumX[i - 1] + v;
            sumXsq[i] = i == 0 ? v * v : sumXsq[i - 1] + v * v;
            matrix[0][i] = Ssq(0, i, sumX, sumXsq);
            back[0][i] = 0;
        }
        for (int c = 1; c < k; c++)
            FillColumn(c < k - 1 ? c : n - 1, n - 1, c, matrix, back, sumX, sumXsq);
        var starts = new int[k];
        int right = n - 1;
        for (int c = k - 1; c >= 0; c--)
        {
            int left = back[c][right];
            starts[c] = left;
            if (c > 0) right = left - 1;
        }
        return starts;
    }

    static double Ssq(int j, int i, double[] sumX, double[] sumXsq)
    {
        double sji;
        if (j > 0)
        {
            double mu = (sumX[i] - sumX[j - 1]) / (i - j + 1);
            sji = sumXsq[i] - sumXsq[j - 1] - (i - j + 1) * mu * mu;
        }
        else sji = sumXsq[i] - sumX[i] * sumX[i] / (i + 1);
        return sji < 0 ? 0 : sji;
    }

    static void FillColumn(int iMin, int iMax, int c, double[][] matrix, int[][] back, double[] sumX, double[] sumXsq)
    {
        if (iMin > iMax) return;
        int i = (iMin + iMax) / 2;
        matrix[c][i] = matrix[c - 1][i - 1];
        back[c][i] = i;
        int jlow = c;
        if (iMin > c) jlow = Math.Max(jlow, back[c][iMin - 1]);
        jlow = Math.Max(jlow, back[c - 1][i]);
        int jhigh = i - 1;
        if (iMax < matrix[0].Length - 1) jhigh = Math.Min(jhigh, back[c][iMax + 1]);
        for (int j = jhigh; j >= jlow; --j)
        {
            double sji = Ssq(j, i, sumX, sumXsq);
            if (sji + matrix[c - 1][jlow - 1] >= matrix[c][i]) break;
            double sjlowi = Ssq(jlow, i, sumX, sumXsq);
            double ssqjlow = sjlowi + matrix[c - 1][jlow - 1];
            if (ssqjlow < matrix[c][i]) { matrix[c][i] = ssqjlow; back[c][i] = jlow; }
            jlow++;
            double ssqj = sji + matrix[c - 1][j - 1];
            if (ssqj < matrix[c][i]) { matrix[c][i] = ssqj; back[c][i] = j; }
        }
        FillColumn(iMin, i - 1, c, matrix, back, sumX, sumXsq);
        FillColumn(i + 1, iMax, c, matrix, back, sumX, sumXsq);
    }

    /// <summary>A break as a legend writes it: thousands grouped from 1000 on, else four significant digits.</summary>
    internal static string Format(double v) =>
        Math.Abs(v) >= 1000 ? v.ToString("#,0", CultureInfo.InvariantCulture) : v.ToString("G4", CultureInfo.InvariantCulture);
}

// Process nodes: a classification of many values is not computed again every frame, and the outputs keep their
// identity while the inputs keep their content (the node-design skill, section 6) - a Values spread from a ForEach is a
// new object every frame with the same numbers.

/// <summary>Divides numbers into classes and gives the breaks, for StyleByValue's Breaks and a legend.</summary>
/// <remarks>Values that are not numbers are left out, and Logarithmic leaves out values not above 0; Error Message counts them.</remarks>
[ProcessNode(Name = "Classify", Category = "Globe.Styles")]
public sealed class GlobeClassifyNode
{
    readonly ClassifyOutputs _out = new();

    /// <param name="values">The numbers to classify.</param>
    /// <param name="method">How the classes are found.</param>
    /// <param name="classes">How many classes. Fewer when there are fewer different values.</param>
    /// <param name="counts">How many values fall into each class.</param>
    /// <param name="labels">Each class as text, "from – to", for a legend.</param>
    /// <param name="success">False when some values were left out or there are fewer classes than asked.</param>
    /// <param name="errorMessage">What was left out and why; empty when nothing was.</param>
    /// <returns>Classes + 1 numbers, from the smallest value to the largest.</returns>
    [return: Pin(Name = "Breaks")]
    public Spread<double> Update(IEnumerable<double>? values, out Spread<int> counts, out Spread<string> labels, out bool success, out string errorMessage,
        ClassifyMethod method = ClassifyMethod.Quantile, int classes = 5)
        => _out.Update(values?.ToArray() ?? Array.Empty<double>(), method, classes, out counts, out labels, out success, out errorMessage);
}

/// <summary>Divides the features' values of a numeric attribute into classes and gives the breaks, for StyleByValue's Breaks.</summary>
/// <remarks>A feature without a number in the attribute is left out, as StyleByValue leaves it undrawn; Error Message counts it.</remarks>
[ProcessNode(Name = "Classify (Features)", Category = "Globe.Styles")]
public sealed class GlobeClassifyFeaturesNode
{
    readonly ClassifyOutputs _out = new();

    /// <param name="features">The features, as FeatureLayer takes them.</param>
    /// <param name="attribute">The name of the numeric attribute, as StyleByValue's.</param>
    /// <param name="method">How the classes are found.</param>
    /// <param name="classes">How many classes. Fewer when there are fewer different values.</param>
    /// <param name="counts">How many features fall into each class.</param>
    /// <param name="labels">Each class as text, "from – to", for a legend.</param>
    /// <param name="success">False when some features were left out or there are fewer classes than asked.</param>
    /// <param name="errorMessage">What was left out and why; empty when nothing was.</param>
    /// <returns>Classes + 1 numbers, from the smallest value to the largest.</returns>
    [return: Pin(Name = "Breaks")]
    public Spread<double> Update(IEnumerable<IFeature>? features, out Spread<int> counts, out Spread<string> labels, out bool success, out string errorMessage,
        string attribute = "", ClassifyMethod method = ClassifyMethod.Quantile, int classes = 5)
    {
        // a missing attribute reads as NaN, so the core counts it as "not a number"
        var name = attribute ?? "";
        var values = features?.Select(f => f is null ? double.NaN : StyleValues.Number(f, name) ?? double.NaN).ToArray() ?? Array.Empty<double>();
        return _out.Update(values, method, classes, out counts, out labels, out success, out errorMessage);
    }
}

/// <summary>The outputs of a Classify node, kept while its inputs keep their content.</summary>
internal sealed class ClassifyOutputs
{
    double[]? _values;
    (ClassifyMethod, int) _key;
    Spread<double> _breaks = Spread<double>.Empty;
    Spread<int> _counts = Spread<int>.Empty;
    Spread<string> _labels = Spread<string>.Empty;
    string _error = "";

    /// <summary>How many times the classes were computed: it should reach 1 and stay there.</summary>
    internal int Computed { get; private set; }

    public Spread<double> Update(double[] values, ClassifyMethod method, int classes, out Spread<int> counts, out Spread<string> labels,
        out bool success, out string errorMessage)
    {
        var key = (method, classes);
        // NaN never equals itself: compare the bits
        bool same = _values is not null && key == _key && values.Length == _values.Length
            && values.AsSpan().SequenceEqual(_values, BitEquality.Instance);
        if (!same)
        {
            _values = values; _key = key; Computed++;
            var c = Classification.Of(values, method, classes);
            _breaks = c.Breaks.ToSpread();
            _counts = c.Counts.ToSpread();
            _labels = c.Labels.ToSpread();
            _error = c.Error;
        }
        counts = _counts; labels = _labels;
        Outcome.Set(_error, out success, out errorMessage);
        return _breaks;
    }

    sealed class BitEquality : IEqualityComparer<double>
    {
        public static readonly BitEquality Instance = new();
        public bool Equals(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
        public int GetHashCode(double v) => v.GetHashCode();
    }
}

public static partial class GlobeStyleNodes
{
    static readonly Dictionary<(PaletteScheme, int, bool), Spread<Color4>> Made = new();

    // Static, as a colour constant: the same scheme and count give the same spread (built once, from the generated
    // table - constants, not the user's data, so the memo is no hidden cache of theirs).
    /// <summary>Count colours of a scheme, for StyleByValue's Colors: ColorBrewer's schemes and the viridis family.</summary>
    /// <remarks>ColorBrewer's own colours for 3 to 9 classes (11 for the diverging schemes); outside that, blended from its largest set.</remarks>
    /// <param name="scheme">The colour scheme.</param>
    /// <param name="count">How many colours, at least 1.</param>
    /// <param name="reverse">Gives the colours in the opposite order.</param>
    /// <returns>The colours, from the scheme's first to its last.</returns>
    [return: Pin(Name = "Colors")]
    public static Spread<Color4> Palette(PaletteScheme scheme = PaletteScheme.YlOrRd, int count = 5, bool reverse = false)
    {
        count = Math.Clamp(count, 1, 256);
        lock (Made)
        {
            if (Made.TryGetValue((scheme, count, reverse), out var made)) return made;
            var colors = Colors(scheme, count);
            if (reverse) Array.Reverse(colors);
            return Made[(scheme, count, reverse)] = colors.ToSpread();
        }
    }

    internal static Color4[] Colors(PaletteScheme scheme, int count)
    {
        if (PaletteData.Ramps.TryGetValue(scheme, out var ramp))
        {
            // d3's ramp: the colour at floor(t n) of 256, t from 0 to 1
            var all = Hexes(ramp);
            return Enumerable.Range(0, count).Select(i => all[Math.Min(all.Length - 1, (int)Math.Floor((count == 1 ? 0.5 : (double)i / (count - 1)) * all.Length))]).ToArray();
        }
        var (first, lists) = PaletteData.Brewer[scheme];
        int at = count - first;
        if (at >= 0 && at < lists.Length) return Hexes(lists[at]);
        // outside ColorBrewer's counts: evenly along its largest set (d3 blends by a spline; straight here)
        var most = Hexes(lists[^1]);
        return Enumerable.Range(0, count).Select(i => StyleValues.Ramp(most, count == 1 ? 0.5 : (double)i / (count - 1))).ToArray();
    }

    static Color4[] Hexes(string s)
    {
        var c = new Color4[s.Length / 6];
        for (int i = 0; i < c.Length; i++) c[i] = GlobeStyleByValueNode.Hex(int.Parse(s.AsSpan(i * 6, 6), NumberStyles.HexNumber));
        return c;
    }
}
