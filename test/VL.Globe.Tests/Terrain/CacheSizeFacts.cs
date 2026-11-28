using VL.Globe.Tests.MapLibre;

namespace VL.Globe.Tests.Terrain;

// 2026-11-29: the caches are sized from the view (CacheSize), and the DEM atlas grows - a fixed 600 / 400 / 256 were
// all reached by one view of 298 tiles, and what did not fit was fetched again or drawn flat.
public class CacheSizeFacts
{
    [Fact]
    public void AKindKeepsFiveViewsBetweenItsFloorAndItsBudget()
    {
        Assert.Equal(150, CacheSize.For(10, 150, 350_000, 512L << 20));    // a small view keeps the floor
        Assert.Equal(500, CacheSize.For(100, 150, 350_000, 512L << 20));   // five times the view
        Assert.Equal((int)((512L << 20) / 350_000), CacheSize.For(1000, 150, 350_000, 512L << 20));   // the budget
    }

    [Fact]
    public void TheDemAtlasGrowsRatherThanLeaveATileFlat()
    {
        var slots = GpuFixtureRenderer.Locked(() =>
        {
            using var atlas = new DemAtlas(GpuFixtureRenderer.Device);
            var result = new List<int>();
            for (int i = 0; i < 300; i++)
            {
                var tile = new DemTile { Key = new TileKey(12, 2000 + i, 1500), Heights = new float[DemTile.Stride * DemTile.Stride] };
                result.Add(atlas.SlotOf(tile, frame: 7));
            }
            result.Add(atlas.Capacity);
            return result;
        });
        int capacity = slots[^1];
        Assert.All(slots.Take(300), s => Assert.InRange(s, 0, capacity - 1));
        Assert.Equal(300, slots.Take(300).Distinct().Count());
        Assert.Equal(512, capacity);
    }
}
