using VL.Globe.Engine.Gpu;

namespace VL.Globe.Tests.Gpu;

// Dashes (docs/DESIGN-DATAVIZ.md step 3, line-dasharray): every vertex of a line carries its distance along the line,
// GL JS's linesofar, and the shader places the dashes by it. MapLibre's own line-dasharray render tests are the picture
// check (MapLibreGpuRenderFacts); these hold the distances themselves.
public class LineDashFacts
{
    static List<ExtrudedVertex> Tessellate(IReadOnlyList<(double X, double Y)> line, string join = "miter", string cap = "butt",
        bool polygon = false, double max = double.PositiveInfinity)
    {
        var into = new List<ExtrudedVertex>();
        LineTessellator.TessellateExtruded(line, polygon, join, cap, 2, 1.05, 10, 0, into, max);
        return into;
    }

    // the distance along the line to a point on it
    static double Along(IReadOnlyList<(double X, double Y)> line, double x, double y)
    {
        double walked = 0, best = double.PositiveInfinity, at = 0;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var (ax, ay) = line[i]; var (bx, by) = line[i + 1];
            double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            double t = len == 0 ? 0 : Math.Clamp(((x - ax) * (bx - ax) + (y - ay) * (by - ay)) / (len * len), 0, 1);
            double px = ax + t * (bx - ax), py = ay + t * (by - ay), d = (px - x) * (px - x) + (py - y) * (py - y);
            if (d < best) { best = d; at = walked + t * len; }
            walked += len;
        }
        return at;
    }

    public static IEnumerable<object[]> Joins() => new[] { "miter", "bevel", "round" }.Select(j => new object[] { j });

    [Theory]
    [MemberData(nameof(Joins))]
    public void EachVertexCarriesItsDistanceAlongTheLine(string join)
    {
        var line = new List<(double X, double Y)> { (0, 0), (100, 0), (100, 50), (160, 130), (40, 200) };
        foreach (var v in Tessellate(line, join))
            Assert.Equal(Along(line, v.X, v.Y), v.D, 6);
    }

    [Fact]
    public void ARingsDistanceGoesOnceRound()
    {
        var ring = new List<(double X, double Y)> { (0, 0), (100, 0), (100, 100), (0, 100), (0, 0) };
        var vs = Tessellate(ring, polygon: true);
        Assert.Equal(0, vs.Min(v => v.D), 6);
        Assert.Equal(400, vs.Max(v => v.D), 6);
    }

    // GL JS's addCurrentVertex: past half the distance the buffer holds, the vertex again with 0
    [Fact]
    public void TheDistanceStartsAgainPastHalfTheBuffersRange()
    {
        var line = Enumerable.Range(0, 11).Select(i => (i * 300.0, 0.0)).ToList();   // 3000 units
        var vs = Tessellate(line, max: 2048);
        Assert.True(vs.Max(v => v.D) <= 1024 + 300 + 1e-9);
        Assert.Contains(vs, v => v.D == 0 && v.X > 0);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(300.375)]
    [InlineData(2047.875)]
    public void AVertexHoldsTheDistanceInGlJsSteps(double d)
    {
        var v = new VectorVertex { LineDistance = d };
        Assert.Equal(Math.Floor(d * 8) / 8, v.LineDistance, 9);
    }

    [Fact]
    public void ThePatternGoesToTheShaderAsRunningEnds()
    {
        var dash = VectorRenderer.DashDraw.Of(new double[] { 2, 1, 0.5 }, round: true, scale: 0.5);
        Assert.Equal(new global::Stride.Core.Mathematics.Vector4(2, 3, 3.5f, 3.5f), dash.Ends0);
        Assert.Equal(new global::Stride.Core.Mathematics.Vector4(3, 3.5f, 1, 0.5f), dash.Info);
    }
}
