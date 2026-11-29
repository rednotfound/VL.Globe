namespace VL.Globe.Tests.Gpu;

// 2026-11-29: walls in one plane facing the same way flickered (Hong Kong's podiums under their towers): the wall
// spanning less yields what both span where both stand (VectorBucketBuilder.CoveredWalls).
public class CoveredWallsFacts
{
    static VectorBucketBuilder.Wall W(double ax, double bx, double floor, double height, double ny = -1)
        => new((ax, 0), (bx, 0), floor, height, 0, ny);

    [Fact]
    public void APodiumsWallUnderATowersIsCutWhereTheTowerStands()
    {
        // podium wall 0..100 along y = 0, 4 m; the tower's wall 30..60 in the same line, 118 m, facing the same way
        var pieces = VectorBucketBuilder.CoveredWalls(new() { W(0, 100, 0, 4), W(30, 60, 0, 118) });
        Assert.Equal(new[] { new VectorBucketBuilder.WallPiece(0, 0.3, 0, 4), new VectorBucketBuilder.WallPiece(0.6, 1, 0, 4) },
            pieces[0]!.Select(p => p with { T0 = Math.Round(p.T0, 6), T1 = Math.Round(p.T1, 6) }));
        Assert.Null(pieces[1]);   // the tower's wall whole
    }

    [Fact]
    public void APodiumsTopMetreGoesUnderATowerPartStandingFromIt()
    {
        // the podium 0-8 m, the tower's part from 7 m to 103 m over the same stretch: the podium keeps 0-7 m there
        var pieces = VectorBucketBuilder.CoveredWalls(new() { W(0, 100, 0, 8), W(0, 100, 7, 103) });
        Assert.Equal(new[] { new VectorBucketBuilder.WallPiece(0, 1, 0, 7) }, pieces[0]!);
        Assert.Null(pieces[1]);
    }

    [Fact]
    public void OfTwoWallsTheSameTheFirstStays()
    {
        var pieces = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(0, 50, 0, 20) });
        Assert.Null(pieces[0]);
        Assert.Empty(pieces[1]!);
    }

    [Fact]
    public void WallsBackToBackOrApartInHeightAreLeftAlone()
    {
        var apart = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(50, 0, 0, 20, ny: 1) });
        Assert.All(apart, Assert.Null);
        var stacked = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(0, 50, 20, 60) });
        Assert.All(stacked, Assert.Null);
    }
}
