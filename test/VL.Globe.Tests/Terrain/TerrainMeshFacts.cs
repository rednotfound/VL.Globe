namespace VL.Globe.Tests.Terrain;

// ROADMAP 0.2 steps 1.2-1.3: the globe's opaque tiles on the terrain (TileGeometry with a height) and the square
// a GPU item is raised by (GpuVectorTiles.SquareOf) - the CPU half of "one height function for every pass".
public class TerrainMeshFacts
{
    static readonly TileKey Tile = new(14, 8540 * 1 + 0, 5830);

    [Fact]
    public void ATerrainTileHas64CellsAndASkirtRing()
    {
        var (_, offsets, _, uv) = TileGeometry.RelativeVertices(Tile, (u, v) => 1000, 50);
        int side = TileGeometry.TerrainSegments + 1;
        Assert.Equal(side * side + 4 * side, offsets.Length);
        var indices = TileGeometry.IndicesFor(Tile, terrain: true);
        Assert.Equal(64 * 64 * 6 + 4 * 64 * 6, indices.Length);
        Assert.True(indices.Max() < offsets.Length);
        Assert.Equal(new global::Stride.Core.Mathematics.Vector2(1, 1), uv[side * side - 1]);
    }

    [Fact]
    public void AVertexIsRaisedByItsHeightAndTheSkirtBelowIt()
    {
        const float H = 2000, Skirt = 300;
        var (centre, flat, _, _) = TileGeometry.RelativeVertices(Tile, (u, v) => 0, Skirt);
        var (_, raised, _, _) = TileGeometry.RelativeVertices(Tile, (u, v) => H, Skirt);
        int side = TileGeometry.TerrainSegments + 1;
        double Radius(global::Stride.Core.Mathematics.Vector3 o) => (centre + new D3(o.X, o.Y, o.Z)).Length * TileGeometry.EarthRadius;
        int mid = 32 * side + 32;
        Assert.Equal(H, Radius(raised[mid]) - Radius(flat[mid]), 0.05);
        // the skirt's first vertex is the north-west corner, lowered by Skirt from the raised corner
        int skirt0 = side * side;
        Assert.Equal(Skirt, Radius(raised[0]) - Radius(raised[skirt0]), 0.05);
    }

    [Fact]
    public void TheHeightFunctionIsTheDemTileThroughItsRectangle()
    {
        var pyramid = new DemPyramid();
        var dem = new TileKey(12, 2135, 1457);
        var heights = new float[256 * 256];
        for (int j = 0; j < 256; j++) for (int i = 0; i < 256; i++) heights[j * 256 + i] = i * 10 + j;
        pyramid.Add(dem, heights, 256);
        var globe = new TileKey(14, 2135 * 4 + 3, 1457 * 4 + 1);   // its east column, second row
        var source = GlobeTerrain.Create("https://example.invalid/{z}/{x}/{y}.png", TerrainEncoding.Terrarium, 256, 15, "test");
        // u = 0.5 in the globe tile is the DEM tile's u = 0.875: pixel 223.5 -> 10 x 223.5 + row
        float h = DemPyramid.Sample(pyramid.Get(dem)!, 0.875f, 0.375f);
        Assert.Equal(10 * 223.5f + 95.5f, h, 0.01f);
        var rect = GpuVectorTiles.Rect(dem, globe);
        Assert.Equal(0.75f, rect.X); Assert.Equal(0.25f, rect.Y); Assert.Equal(1f, rect.Z); Assert.Equal(0.5f, rect.W);
        Assert.NotNull(source);
    }

    [Fact]
    public void AnItemIsRaisedByTheSquareItIsClippedTo()
    {
        var bucket = new TileKey(13, 4270, 2915);
        Assert.Equal(bucket, GpuVectorTiles.SquareOf(bucket, VectorDrawList.Widen(new(0, 0, 1, 1))));
        // the south-east quarter: the child (14, 2x + 1, 2y + 1)
        Assert.Equal(new TileKey(14, 8541, 5831), GpuVectorTiles.SquareOf(bucket, VectorDrawList.Widen(new(0.5f, 0.5f, 1, 1))));
        // a sixteenth, column 2, row 3
        Assert.Equal(new TileKey(15, 4270 * 4 + 2, 2915 * 4 + 3), GpuVectorTiles.SquareOf(bucket, VectorDrawList.Widen(new(0.5f, 0.75f, 0.75f, 1))));
    }

    [Fact]
    public void TheSkirtIsAFifthOfTheTileAtMost1500m()
    {
        Assert.Equal(1500, GpuVectorTiles.SkirtMetres(new TileKey(5, 0, 0)));
        Assert.Equal(40075016.686 / (1 << 16) / 5, GpuVectorTiles.SkirtMetres(new TileKey(16, 0, 0)), 0.01);
    }

    // A vector tile's DEM table is as fine as the finest globe tile shown inside it (2026-12-19, Hong Kong: a z14 tile
    // over z17-z18 globe tiles, a table of z16 cells, the roads under the opaque mesh)
    [Fact]
    public void Finest_under_gives_every_ancestor_the_finest_shown_tile_inside_it()
    {
        var fine = new TileKey(18, (Tile.X << 4) + 3, (Tile.Y << 4) + 5);
        var coarse = new TileKey(16, (Tile.X << 2) + 2, Tile.Y << 2);
        var elsewhere = new TileKey(15, 0, 0);
        var finest = GpuVectorTiles.FinestUnder(new[] { coarse, fine, elsewhere });
        Assert.Equal(18, finest[Tile]);
        Assert.Equal(16, finest[coarse]);
        Assert.Equal(18, finest[new TileKey(0, 0, 0)]);
        Assert.Equal(15, finest[new TileKey(1, 0, 0)]);
        Assert.False(finest.ContainsKey(new TileKey(17, (Tile.X << 3), (Tile.Y << 3))));
        Assert.True(18 - Tile.Zoom <= GpuVectorTiles.MaxTableLevels);
    }
}
