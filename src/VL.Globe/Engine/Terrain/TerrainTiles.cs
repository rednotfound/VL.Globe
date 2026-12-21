using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace VL.Globe.Engine.Terrain;

// A terrain source's tiles (ROADMAP 0.2 step 1): fetched through the source's HTTP client and disk cache,
// decoded on the thread pool, added to the DemPyramid on the main thread, a few a frame. As RasterTiles:
// coarse first, nearest first, a failed answer never asked again. A 404 is normal (Mapterhorn's tiles stop
// where each source's resolution does): what is under it is not asked for either, the ancestor serves.
internal sealed class TerrainTiles : IDisposable
{
    // Coupling (docs/RESEARCH-TERRAIN.md section 3): a globe tile at zoom L draws on a 64-cell grid against
    // the DEM at L - 2, a vertex a DEM pixel - MapLibre's 128 grid against 512 px one level coarser.
    public const int LevelsBelow = 2;
    const int KeepZoom = 4;
    // the view's DEM tiles five times over (CacheSize); one is 258 x 258 floats, 266 KB, 256 MB in all
    int _keepTiles = 400;

    readonly GlobeTerrain _source;
    readonly int _inside;   // the levels a source tile adds inside: 512 px = 1
    readonly int _maxKey;   // the finest internal level the source has
    readonly Dictionary<TileKey, Task<float[]?>> _jobs = new();
    readonly HashSet<TileKey> _failed = new();
    readonly DemPyramid _pyramid = new();
    int _frame;
    volatile bool _disposed;

    public TerrainTiles(GlobeTerrain source)
    {
        _source = source;
        _inside = DemPyramid.LevelsInside(source.TileSize);
        _maxKey = source.MaxZoom + _inside;
    }

    public GlobeTerrain Source => _source;
    /// <summary>The finest level of DEM tile inside (the source's finest zoom plus the levels a source tile is split into).</summary>
    public int MaxKey => _maxKey;
    public DemPyramid Pyramid => _pyramid;
    public int Loading => _jobs.Count;
    public int Requests { get; private set; }
    public string LastError { get; private set; } = "";
    long _bytes;
    public long Bytes => System.Threading.Interlocked.Read(ref _bytes);

    /// <summary>The internal DEM tile a globe tile wants: L − 2, at most the source's finest.</summary>
    public TileKey Want(TileKey globeTile) => globeTile.AncestorAt(Math.Min(Math.Max(0, globeTile.Zoom - LevelsBelow), _maxKey));

    /// <summary>The DEM tile a globe tile is drawn with now: the finest delivered at or above the one it wants.</summary>
    public DemTile? For(TileKey globeTile)
    {
        var t = _pyramid.Best(Want(globeTile));
        if (t is not null) t.LastUsed = _frame;
        return t;
    }

    /// <summary>The height function a globe tile's mesh is built with on the CPU: GlobeVector.sdsl's Elevation, in C#.</summary>
    // (u, v) in the globe tile -> the DEM tile's uv through the same rectangle the GPU gets (DemRect), sampled with
    // DemPyramid.Sample, times the exaggeration. No DEM yet: 0, as the GPU draws the square without one.
    public Func<double, double, float> HeightOf(TileKey globeTile, DemTile? dem)
    {
        if (dem is null) return static (_, _) => 0f;
        var r = GpuVectorTiles.Rect(dem.Key, globeTile);
        float exaggeration = _source.Exaggeration;
        return (u, v) => DemPyramid.Sample(dem, r.X + (r.Z - r.X) * (float)u, r.Y + (r.W - r.Y) * (float)v) * exaggeration;
    }

    /// <summary>Takes what arrived and asks for what the globe tiles lack; gives back the DEM tiles whose heights changed.</summary>
    public List<DemTile> Step(IReadOnlyList<TileKey> wanted, int frame, int maxRequests)
    {
        _frame = frame;
        var changed = new List<DemTile>();
        foreach (var (key, job) in _jobs.Where(kv => kv.Value.IsCompleted).ToList())
        {
            _jobs.Remove(key);
            if (job.IsCompletedSuccessfully && job.Result is { } heights)
            {
                int size = (int)Math.Round(Math.Sqrt(heights.Length));
                foreach (var t in _pyramid.Add(key, heights, size))
                {
                    t.LastUsed = frame;
                    if (!changed.Contains(t)) changed.Add(t);
                }
            }
            else
            {
                _failed.Add(key);
                if (job.Exception is { } x && !RecentError.IsMissingTile(x)) { LastError = $"{key}: {x.InnerException?.GetType().Name} {x.InnerException?.Message}"; _source.Errors.Report($"terrain failed: {x.InnerException?.Message}"); }
            }
        }
        // the source tiles under the wanted DEM tiles, coarse first
        var keys = wanted.Select(g => Available(SourceKey(Want(g)), _failed)).Distinct().ToList();
        _keepTiles = CacheSize.For(keys.Count << (2 * _inside), 100, 266_000, 256L << 20);
        foreach (var k in DrawSet.Requests(keys, Asked))
        {
            if (_jobs.Count >= Math.Max(1, maxRequests)) break;
            if (Gone(k)) continue;
            Request(k);
        }
        foreach (var w in wanted) For(w);
        if (frame % 30 == 0) Evict();
        return changed;
    }

    // a source tile and the internal tiles it makes
    TileKey SourceKey(TileKey internalKey) => internalKey.Zoom >= _inside ? internalKey.AncestorAt(internalKey.Zoom - _inside) : new TileKey(0, 0, 0);
    TileKey FirstInside(TileKey sourceKey) => new(sourceKey.Zoom + _inside, sourceKey.X << _inside, sourceKey.Y << _inside);

    bool Asked(TileKey sourceKey) => _jobs.ContainsKey(sourceKey) || _failed.Contains(sourceKey) || _pyramid.Contains(FirstInside(sourceKey));

    // The source tile to ask for in place of a wanted one: itself, or - when it or an ancestor answered 404 - the
    // parent of the coarsest that did. "The ancestor serves" needs the ancestor asked for: until 2026-12-20 only the
    // wanted tiles and FallbackZoom were, so where Mapterhorn stops at z12 (Hong Kong) a view whose tiles all wanted
    // z13+ stood on zoom 2's heights. One level a round trip: each 404 moves the ask one level up.
    internal static TileKey Available(TileKey key, IReadOnlySet<TileKey> failed)
    {
        var ask = key;
        for (var a = key; ; a = a.Parent)
        {
            if (failed.Contains(a)) ask = a.Parent;
            if (a.Zoom == 0) break;
        }
        return ask;
    }

    // a source tile under one that failed does not exist either
    bool Gone(TileKey k)
    {
        for (var a = k; a.Zoom > 0;) { a = a.Parent; if (_failed.Contains(a)) return true; }
        return false;
    }

    void Request(TileKey key)
    {
        Requests++;
        var http = _source.Http;
        var encoding = _source.Encoding;
        _jobs[key] = Task.Run(async () =>
        {
            var bytes = await http.GetTileAsync(new BruTile.TileInfo { Index = new BruTile.TileIndex(key.X, key.Y, key.Zoom) }).ConfigureAwait(false);
            if (bytes is not { Length: > 0 } || _disposed) return null;
            System.Threading.Interlocked.Add(ref _bytes, bytes.Length);
            return DemDecode.Decode(bytes, encoding, out _);
        });
    }

    // the least recently used beyond _keepTiles, never zoom 4 and coarser (the stand-ins of last resort)
    void Evict()
    {
        if (_pyramid.Count <= _keepTiles) return;
        foreach (var t in _pyramid.Tiles.Where(t => t.Key.Zoom > KeepZoom && t.LastUsed < _frame).OrderBy(t => t.LastUsed)
                     .Take(_pyramid.Count - _keepTiles).ToList())
            _pyramid.Remove(t.Key);
    }

    public void Dispose() => _disposed = true;
}
