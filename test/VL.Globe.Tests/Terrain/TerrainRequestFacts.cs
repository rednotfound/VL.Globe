using VL.Globe.Engine.Terrain;

namespace VL.Globe.Tests.Terrain;

// 2026-12-20: Mapterhorn answers 404 above z12 in Hong Kong. A failed tile was never asked again and its ancestors
// were never asked at all - only zoom 2, the fallback - so a view whose tiles all wanted z13+ stood on zoom 2's
// heights (the Peak at 85 m instead of ~260 m, found by Probe-View).
public class TerrainRequestFacts
{
    [Fact]
    public void AWantedTileIsAskedForItselfWhileNothingFailed()
    {
        var key = new TileKey(16, 53554, 28610);
        Assert.Equal(key, TerrainTiles.Available(key, new HashSet<TileKey>()));
    }

    [Fact]
    public void AfterA404TheParentOfTheCoarsestFailedTileIsAsked()
    {
        var key = new TileKey(16, 53554, 28610);
        var failed = new HashSet<TileKey> { key.AncestorAt(14), key.AncestorAt(13) };
        Assert.Equal(key.AncestorAt(12), TerrainTiles.Available(key, failed));
    }

    [Fact]
    public void TheAskClimbsOneLevelForEach404UntilATileAnswers()
    {
        // the server has z12 and nothing finer: from z16 the ask walks up one level per failed answer
        var key = new TileKey(16, 53554, 28610);
        var failed = new HashSet<TileKey>();
        var asked = new List<int>();
        for (int round = 0; round < 10; round++)
        {
            var ask = TerrainTiles.Available(key, failed);
            asked.Add(ask.Zoom);
            if (ask.Zoom <= 12) break;
            failed.Add(ask);
        }
        Assert.Equal(new[] { 16, 15, 14, 13, 12 }, asked);
    }
}
