namespace VL.Globe.Tests.Gpu;

// 2026-11-29: walls in one plane facing the same way flickered (Hong Kong's podiums under their towers): the wall
// another holds within its height is left out where it is held (VectorBucketBuilder.CoveredWalls).
public class CoveredWallsFacts
{
    static VectorBucketBuilder.Wall W(double ax, double bx, double floor, double height, double ny = -1)
        => new((ax, 0), (bx, 0), floor, height, 0, ny);

    [Fact]
    public void APodiumsWallUnderATowersIsCutWhereTheTowerStands()
    {
        // podium wall 0..100 along y = 0, 4 m; the tower's wall 30..60 in the same line, 118 m, facing the same way
        var pieces = VectorBucketBuilder.CoveredWalls(new() { W(0, 100, 0, 4), W(30, 60, 0, 118) });
        Assert.NotNull(pieces[0]);
        Assert.Equal(2, pieces[0]!.Count);
        Assert.Equal(0, pieces[0]![0].Item1, 6); Assert.Equal(0.3, pieces[0]![0].Item2, 6);
        Assert.Equal(0.6, pieces[0]![1].Item1, 6); Assert.Equal(1, pieces[0]![1].Item2, 6);
        Assert.Null(pieces[1]);   // the tower's wall whole
    }

    [Fact]
    public void OfTwoWallsTheSameTheFirstStays()
    {
        var pieces = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(0, 50, 0, 20) });
        Assert.Null(pieces[0]);
        Assert.Empty(pieces[1]!);
    }

    [Fact]
    public void WallsBackToBackOrNotHeldAreLeftAlone()
    {
        // facing apart (two buildings side by side): culled as back faces, not here
        var apart = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(50, 0, 0, 20, ny: 1) });
        Assert.All(apart, Assert.Null);
        // a taller wall above a lower one's top does not hold it (5..30 over 0..20)
        var above = VectorBucketBuilder.CoveredWalls(new() { W(0, 50, 0, 20), W(0, 50, 5, 30) });
        Assert.All(above, Assert.Null);
    }
}
