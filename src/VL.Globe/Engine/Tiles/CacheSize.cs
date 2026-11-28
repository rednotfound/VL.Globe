namespace VL.Globe.Engine.Tiles;

// How many of a kind of tile to keep: from the view, not a number guessed once (the user, 2026-11-29: every kind
// with the same fixed limit "有点怪"). MapLibre's SourceCache sizes its cache from the tiles the viewport holds,
// five times over (_updateCacheSize); each kind here does the same with what it wants this frame, held between a
// floor (a small view still keeps the way back) and a ceiling from what one of its tiles costs in memory.
// A cache never evicts what this frame draws: a view wanting more than the ceiling keeps them all.
internal static class CacheSize
{
    public const int ViewsKept = 5;

    /// <param name="inView">The tiles of this kind the view wants now.</param>
    /// <param name="floor">Kept however small the view.</param>
    /// <param name="tileBytes">What one tile costs.</param>
    /// <param name="budgetBytes">What the kind may hold at most.</param>
    public static int For(int inView, int floor, long tileBytes, long budgetBytes)
    {
        int ceiling = (int)System.Math.Max(floor, budgetBytes / System.Math.Max(1, tileBytes));
        return System.Math.Clamp(inView * ViewsKept, floor, ceiling);
    }
}
