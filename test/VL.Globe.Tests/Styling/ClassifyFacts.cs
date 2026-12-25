using NetTopologySuite.Features;
using NetTopologySuite.Geometries;
using Stride.Core.Mathematics;

namespace VL.Globe.Tests.Styling;

// Classification (docs/DESIGN-DATAVIZ.md section 5a): Classify's breaks, StyleByValue's Breaks and Scale, Palette.
// The numbers are checked against an independent computation where one exists: numpy's default quantile (R type 7) by
// hand, natural breaks against an exhaustive search of every split.
public class ClassifyFacts
{
    static Classification Of(ClassifyMethod m, int k, params double[] v) => Classification.Of(v, m, k);

    [Fact]
    public void QuantileBreaksAreRsType7AsNumpyAndQgis()
    {
        // numpy.quantile([1..10], [.25, .5, .75]) = 3.25, 5.5, 7.75
        var c = Of(ClassifyMethod.Quantile, 4, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Assert.Equal(new[] { 1, 3.25, 5.5, 7.75, 10 }, c.Breaks);
        Assert.Equal(new[] { 3, 2, 2, 3 }, c.Counts);
        Assert.Equal("", c.Error);
    }

    [Fact]
    public void NaturalBreaksFindClearGroups()
    {
        var c = Of(ClassifyMethod.NaturalBreaks, 3, 51, 1, 12, 2, 50, 3, 10, 11);
        Assert.Equal(new double[] { 1, 10, 50, 51 }, c.Breaks);
        Assert.Equal(new[] { 3, 3, 2 }, c.Counts);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void NaturalBreaksAreTheLeastSquaredDeviationOfAnySplit(int seed)
    {
        // Ckmeans against every way to cut the sorted values into k runs: the same least total squared deviation
        var r = new Random(seed);
        for (int round = 0; round < 20; round++)
        {
            int n = r.Next(6, 16), k = r.Next(2, 5);
            var v = Enumerable.Range(0, n).Select(_ => Math.Round(r.NextDouble() * 100, 1)).OrderBy(x => x).ToArray();
            if (v.Distinct().Count() < k) continue;
            var starts = Classification.Ckmeans(v, k);
            Assert.Equal(Best(v, k), Sse(v, starts), 6);
        }
    }

    static double Sse(double[] v, int[] starts)
    {
        double total = 0;
        for (int c = 0; c < starts.Length; c++)
        {
            int end = c + 1 < starts.Length ? starts[c + 1] : v.Length;
            var run = v[starts[c]..end];
            double mean = run.Average();
            total += run.Sum(x => (x - mean) * (x - mean));
        }
        return total;
    }

    static double Best(double[] v, int k)
    {
        double best = double.MaxValue;
        void Cut(List<int> starts)
        {
            if (starts.Count == k) { best = Math.Min(best, Sse(v, starts.ToArray())); return; }
            for (int s = starts[^1] + 1; s <= v.Length - (k - starts.Count); s++) { starts.Add(s); Cut(starts); starts.RemoveAt(starts.Count - 1); }
        }
        Cut(new List<int> { 0 });
        return best;
    }

    [Fact]
    public void EqualIntervalAndLogarithmicCutTheRangeEvenly()
    {
        Assert.Equal(new double[] { 0, 2, 4, 6, 8, 10 }, Of(ClassifyMethod.EqualInterval, 5, 0, 3, 10).Breaks);
        var log = Of(ClassifyMethod.Logarithmic, 3, 1, 10, 100, 1000).Breaks;
        Assert.Equal(new double[] { 1, 10, 100, 1000 }, log.Select(b => Math.Round(b, 9)));
    }

    [Fact]
    public void LogarithmicLeavesOutValuesNotAbove0AndSaysSo()
    {
        var c = Of(ClassifyMethod.Logarithmic, 2, 0, -5, 1, 100);
        Assert.Equal(new double[] { 1, 10, 100 }, c.Breaks.Select(b => Math.Round(b, 9)));
        Assert.Equal(new[] { 1, 1 }, c.Counts);
        Assert.Equal("2 of 4 not above 0: left out of Logarithmic", c.Error);
    }

    [Fact]
    public void ValuesThatAreNotNumbersAreLeftOutAndCounted()
    {
        var c = Of(ClassifyMethod.EqualInterval, 2, 0, double.NaN, 10, double.PositiveInfinity);
        Assert.Equal(new double[] { 0, 5, 10 }, c.Breaks);
        Assert.Equal("2 of 4 not a number: left out", c.Error);
    }

    [Fact]
    public void FewerDifferentValuesThanClassesGiveFewerClasses()
    {
        var c = Of(ClassifyMethod.NaturalBreaks, 5, 1, 1, 2, 2, 2);
        Assert.Equal(new double[] { 1, 2, 2 }, c.Breaks);
        Assert.Equal(new[] { 2, 3 }, c.Counts);
        Assert.Contains("2 of 5 classes: only 2 different values", c.Error);
    }

    [Fact]
    public void QuantilesInRepeatedValuesMergeTheEmptyClasses()
    {
        // six 1s of eight: the first three quartiles are all 1
        var c = Of(ClassifyMethod.Quantile, 4, 1, 1, 1, 1, 1, 1, 2, 3);
        Assert.Equal(new double[] { 1, 1.25, 3 }, c.Breaks);
        Assert.Equal(new[] { 6, 2 }, c.Counts);
        Assert.Contains("2 of 4 classes", c.Error);
    }

    [Fact]
    public void NoValuesIsAnError()
    {
        var c = Of(ClassifyMethod.Quantile, 5);
        Assert.Empty(c.Breaks);
        Assert.Equal("no values", c.Error);
    }

    [Fact]
    public void LabelsReadAsALegendDoes()
    {
        var c = Of(ClassifyMethod.EqualInterval, 2, 0.5, 2500);
        Assert.Equal(new[] { "0.5 – 1,250", "1,250 – 2,500" }, c.Labels);
        Assert.Equal("0.1235", Classification.Format(0.123456));
    }

    [Fact]
    public void TheNodeComputesOnceForTheSameNumbersInANewSpread()
    {
        var node = new GlobeClassifyNode();
        var a = node.Update(new[] { 1.0, 2, 3, double.NaN }, out var counts, out _, out bool ok, out string error);
        var b = node.Update(new[] { 1.0, 2, 3, double.NaN }, out var counts2, out _, out _, out _);
        Assert.Same(a, b);
        Assert.Same(counts, counts2);
        Assert.False(ok);
        Assert.Equal("1 of 4 not a number: left out", error);
        var c = node.Update(new[] { 1.0, 2, 3, double.NaN }, out _, out _, out _, out _, classes: 2);
        Assert.NotSame(a, c);
    }

    static readonly GeometryFactory F = new();
    static IFeature Pt(object? v) => new Feature(F.CreatePoint(new Coordinate(139.7, 35.6)), v is null ? new AttributesTable() : new AttributesTable { { "pop", v } });

    [Fact]
    public void ClassifyFeaturesReadsTheAttributeAsStyleByValueDoes()
    {
        var breaks = new GlobeClassifyFeaturesNode().Update(new[] { Pt(0), Pt("10"), Pt(null), Pt("x") }, out var counts, out _, out bool ok, out string error,
            "pop", ClassifyMethod.EqualInterval, 2);
        Assert.Equal(new double[] { 0, 5, 10 }, breaks);
        Assert.Equal(new[] { 1, 1 }, counts);
        Assert.False(ok);
        Assert.Equal("2 of 4 not a number: left out", error);
    }

    // StyleByValue's Breaks and Scale

    static IFeature Box(double v, double w = 139.7) =>
        new Feature(F.CreatePolygon(new[] { new Coordinate(w, 35.6), new Coordinate(w + .01, 35.6), new Coordinate(w + .01, 35.61), new Coordinate(w, 35.6) }),
            new AttributesTable { { "v", v } });

    static FeatureLook[] Looks(GlobeStyle style, params double[] values)
        => new GlobeFeatureLayerNode().Update(out _, out _, values.Select(v => Box(v)).ToArray(), style).Looks!.ToArray();

    static readonly Color4 A = new(1, 0, 0, 1), B = new(0, 1, 0, 1), C = new(0, 0, 1, 1);

    [Fact]
    public void BreaksGiveEachClassItsOwnColour()
    {
        // uneven breaks 0, 1, 10, 100: a value takes the colour of the class it is in, no blend
        var style = new GlobeStyleByValueNode().Update("v", colors: new[] { A, B, C }, breaks: new double[] { 0, 1, 10, 100 });
        var looks = Looks(style, -5, 0, 0.99, 1, 9.9, 10, 100, 500);
        Assert.Equal(new[] { A, A, A, B, B, C, C, C }, looks.Select(l => l.Fill));
    }

    [Fact]
    public void BreaksWithoutColoursTakeColorBrewersOwnColoursForThatManyClasses()
    {
        var style = new GlobeStyleByValueNode().Update("v", breaks: new double[] { 0, 1, 2, 3 });
        var looks = Looks(style, 0.5, 1.5, 2.5);
        Assert.Equal(GlobeStyleNodes.Palette(PaletteScheme.YlOrRd, 3).ToArray(), looks.Select(l => l.Fill));
    }

    [Fact]
    public void BreaksNotAscendingAreNotUsed()
    {
        var style = new GlobeStyleByValueNode().Update("v", 0, 1, colors: new[] { A, C }, breaks: new double[] { 5, 0, 1 });
        Assert.Equal(new Color4(0.5f, 0, 0.5f, 1), Looks(style, 0.5)[0].Fill);
    }

    [Fact]
    public void SqrtAndLogSpreadTheValues()
    {
        var black = new Color4(0, 0, 0, 1); var white = new Color4(1, 1, 1, 1);
        var sqrt = new GlobeStyleByValueNode().Update("v", 0, 100, colors: new[] { black, white }, scale: ValueScale.Sqrt);
        Assert.Equal(0.5f, Looks(sqrt, 25)[0].Fill.R, 5);
        var log = new GlobeStyleByValueNode().Update("v", 1, 100, colors: new[] { black, white }, scale: ValueScale.Log);
        Assert.Equal(0.5f, Looks(log, 10)[0].Fill.R, 5);
    }

    [Fact]
    public void LogLeavesValuesNotAbove0UndrawnAndSaysWhy()
    {
        var log = new GlobeStyleByValueNode().Update("v", 1, 100, scale: ValueScale.Log);
        new GlobeFeatureLayerNode().Update(out bool ok, out string error, new[] { Box(10), Box(0) }, log);
        Assert.False(ok);
        Assert.Contains("no number above 0 in 'v'", error);
        var bad = new GlobeStyleByValueNode().Update("v", 0, 100, scale: ValueScale.Log);
        new GlobeFeatureLayerNode().Update(out _, out string said, new[] { Box(10) }, bad);
        Assert.Contains("StyleByValue: Log needs Min and Max above 0", said);
    }

    [Fact]
    public void TheSameBreaksInANewSpreadKeepTheStyle()
    {
        var node = new GlobeStyleByValueNode();
        var a = node.Update("v", breaks: new double[] { 0, 1, 2 });
        var b = node.Update("v", breaks: new double[] { 0, 1, 2 });
        Assert.Same(a, b);
        Assert.NotSame(a, node.Update("v", breaks: new double[] { 0, 1, 3 }));
    }

    // Palette

    [Fact]
    public void PaletteGivesColorBrewersColours()
    {
        // YlOrRd for 5 classes, colorbrewer2.org: #ffffb2 #fecc5c #fd8d3c #f03b20 #bd0026
        var c = GlobeStyleNodes.Palette(PaletteScheme.YlOrRd, 5);
        Assert.Equal(new[] { 0xffffb2, 0xfecc5c, 0xfd8d3c, 0xf03b20, 0xbd0026 }.Select(GlobeStyleByValueNode.Hex), c);
        Assert.Same(c, GlobeStyleNodes.Palette(PaletteScheme.YlOrRd, 5));
        Assert.Equal(c.Reverse(), GlobeStyleNodes.Palette(PaletteScheme.YlOrRd, 5, reverse: true));
    }

    [Fact]
    public void PaletteBeyondColorBrewersCountsBlendsItsLargestSet()
    {
        var c = GlobeStyleNodes.Palette(PaletteScheme.Blues, 12);
        Assert.Equal(12, c.Count);
        var nine = GlobeStyleNodes.Palette(PaletteScheme.Blues, 9);
        Assert.Equal(nine[0], c[0]);
        Assert.Equal(nine[8], c[11]);
        Assert.Equal(GlobeStyleByValueNode.Hex(0xb2182b), GlobeStyleNodes.Palette(PaletteScheme.RdBu, 11)[1]);
    }

    [Fact]
    public void ViridisRunsFromPurpleToYellow()
    {
        var c = GlobeStyleNodes.Palette(PaletteScheme.Viridis, 2);
        Assert.Equal(GlobeStyleByValueNode.Hex(0x440154), c[0]);
        Assert.Equal(GlobeStyleByValueNode.Hex(0xfde725), c[1]);
    }
}
