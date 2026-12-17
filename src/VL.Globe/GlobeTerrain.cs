using System;
using System.IO;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;
using System.Collections.Generic;
using VL.Core;
using VL.Core.Import;
using VL.Globe.Engine.Terrain;

namespace VL.Globe;

/// <summary>How a terrain server's images encode metres in their colours.</summary>
public enum TerrainEncoding
{
    /// <summary>Mapzen's Terrarium: (R·256 + G + B/256) − 32768. Mapterhorn, AWS Terrain Tiles.</summary>
    Terrarium,
    /// <summary>Mapbox's Terrain-RGB: −10000 + (R·65536 + G·256 + B)·0.1. Mapbox, MapTiler.</summary>
    MapboxRgb,
    /// <summary>Japan's GSI elevation tiles: 0.01 m steps, R·65536 + G·256 + B, 2^23 no data.</summary>
    Gsi,
}

// Terrain (ROADMAP 0.2, docs/RESEARCH-TERRAIN.md): not a layer - an input of its own on Globe, as every
// engine keeps it apart (MapLibre's setTerrain, Cesium's terrainProvider). A value made by a node that holds
// the HTTP client, as the tile layers are.

/// <summary>Where a globe's heights come from: an XYZ server of DEM images, how they encode metres, its credit.</summary>
public sealed class GlobeTerrain
{
    internal GlobeTerrain(HttpTileSource http, TerrainEncoding encoding, int tileSize, int maxZoom, string attribution, string cacheFolder)
    {
        Http = http;
        Encoding = encoding;
        TileSize = tileSize;
        MaxZoom = maxZoom;
        Attribution = attribution;
        CacheFolder = cacheFolder;
    }

    internal HttpTileSource Http { get; }

    // the engine's last failure fetching or decoding a DEM tile, for the node's Error Message
    internal readonly RecentError Errors = new();
    internal TerrainEncoding Encoding { get; }
    /// <summary>The server's tiles' size in pixels (Mapterhorn: 512).</summary>
    internal int TileSize { get; }
    /// <summary>The finest zoom the server may have; finer is drawn from its tiles, and a missing tile from its parent.</summary>
    internal int MaxZoom { get; }
    internal float Exaggeration { get; set; } = 1;
    internal bool Enabled { get; set; }

    /// <summary>The credit the server requires wherever its heights are shown.</summary>
    public string Attribution { get; }

    /// <summary>The folder its tiles are kept in.</summary>
    public string CacheFolder { get; }

    public override string ToString() => Attribution;

    // Mapterhorn (docs/RESEARCH-TERRAIN.md section 1): Terrarium, lossless WebP, 512 px, XYZ, no key, commercial
    // use allowed (its FAQ, 2026-11-28); z18 answers 404 everywhere probed, so 17 is the finest asked for
    internal const string MapterhornUrl = "https://tiles.mapterhorn.com/{z}/{x}/{y}.webp";
    internal const string MapterhornAttribution = "© Mapterhorn";

    internal static GlobeTerrain Create(string url, TerrainEncoding encoding, int tileSize, int maxZoom, string attribution, GlobeTileCache? cache = null)
    {
        cache ??= GlobeTileCache.Default;
        var folder = Path.Combine(cache.RasterFolder, TileSourceFactory.Slug(url));
        var extension = url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "webp" : "png";
        var http = new HttpTileSource(new GlobalSphericalMercator(), url, name: attribution,
            persistentCache: cache.IsOn ? new FileCache(folder, extension, cache.MaxAge) : null,
            attribution: new BruTile.Attribution(attribution), userAgent: TileSourceFactory.UserAgent);
        return new GlobeTerrain(http, encoding, tileSize, maxZoom, attribution, folder);
    }

    internal static GlobeTerrain Mapterhorn(GlobeTileCache? cache = null)
        => Create(MapterhornUrl, TerrainEncoding.Terrarium, 512, 17, MapterhornAttribution, cache);
}


// The nodes (ROADMAP 0.2 step 1.5): as OpenStreetMap and XyzTiles are to raster layers - one for the server we
// recommend, one for any server. Process nodes: each holds an HttpTileSource, whose HttpClient is not released.
// Their own category: terrain is not a layer of the Input but the Globe's Terrain pin.

/// <summary>Mapterhorn's open terrain: the ground's heights for the globe, 30 m worldwide and 1 m in many countries.</summary>
/// <remarks>Connect to the Terrain pin of GlobeWindow or Globe. Fetching is off until Enabled is on. Show the credit.</remarks>
[ProcessNode(Name = "Mapterhorn", Category = "Globe.Terrain")]
public sealed class MapterhornNode : IDisposable
{
    readonly Dictionary<string, GlobeTerrain> _sources = new(StringComparer.OrdinalIgnoreCase);
    readonly NodeWarning _warning;

    public MapterhornNode(NodeContext nodeContext) => _warning = new NodeWarning(nodeContext);
    // tests: no editor to warn in
    internal MapterhornNode() => _warning = new NodeWarning(null);

    public void Dispose() => _warning.Dispose();

    /// <param name="success">False while terrain tiles fail to load.</param>
    /// <param name="errorMessage">What failed in the last seconds; empty when nothing did.</param>
    /// <param name="exaggeration">Heights times this. 1: as they are.</param>
    /// <param name="cache">Where its tiles are kept, from TileCache. Unconnected: the default folder.</param>
    /// <param name="enabled">Fetches and raises the ground while on.</param>
    [return: Pin(Name = "Output")]
    public GlobeTerrain Update(out bool success, out string errorMessage, float exaggeration = 1f, GlobeTileCache? cache = null, bool enabled = false)
    {
        cache ??= GlobeTileCache.Default;
        TileCacheJanitor.Tend(cache);
        if (!_sources.TryGetValue(cache.Key, out var source))
            _sources[cache.Key] = source = GlobeTerrain.Mapterhorn(cache);
        source.Exaggeration = Math.Max(0, exaggeration);
        source.Enabled = enabled;
        Outcome.Set(_warning.Show(enabled ? source.Errors.Recent : ""), out success, out errorMessage);
        return source;
    }
}

/// <summary>Any XYZ server of elevation images as the globe's terrain.</summary>
/// <remarks>Url has {z}, {x} and {y}. Encoding is how the images store metres. Attribution is what the server requires you to show.</remarks>
[ProcessNode(Name = "XyzTerrain", Category = "Globe.Terrain")]
public sealed class XyzTerrainNode : IDisposable
{
    readonly Dictionary<string, GlobeTerrain> _sources = new(StringComparer.Ordinal);
    readonly NodeWarning _warning;

    public XyzTerrainNode(NodeContext nodeContext) => _warning = new NodeWarning(nodeContext);
    // tests: no editor to warn in
    internal XyzTerrainNode() => _warning = new NodeWarning(null);

    public void Dispose() => _warning.Dispose();

    /// <param name="success">False for a URL without {z}, {x} and {y}, or while terrain tiles fail to load.</param>
    /// <param name="errorMessage">What failed; empty when nothing did.</param>
    /// <param name="url">A tile URL template with {z}, {x} and {y}.</param>
    /// <param name="encoding">How the images encode metres.</param>
    /// <param name="attribution">The credit the server requires.</param>
    /// <param name="tileSize">The images' size in pixels: 256 or 512.</param>
    /// <param name="maxZoom">The finest zoom the server has; finer views use its tiles.</param>
    /// <param name="exaggeration">Heights times this. 1: as they are.</param>
    /// <param name="cache">Where its tiles are kept, from TileCache. Unconnected: the default folder.</param>
    /// <param name="enabled">Fetches and raises the ground while on.</param>
    [return: Pin(Name = "Output")]
    public GlobeTerrain? Update(out bool success, out string errorMessage, string url = "", TerrainEncoding encoding = TerrainEncoding.Terrarium, string attribution = "",
        [Pin(Visibility = VL.Model.PinVisibility.Optional)] int tileSize = 256, [Pin(Visibility = VL.Model.PinVisibility.Optional)] int maxZoom = 15,
        float exaggeration = 1f, GlobeTileCache? cache = null, bool enabled = false)
    {
        cache ??= GlobeTileCache.Default;
        TileCacheJanitor.Tend(cache);
        url = (url ?? "").Trim();
        if (url.Length == 0) { Outcome.Set(_warning.Show(""), out success, out errorMessage); return null; }
        if (!url.Contains("{z}") || !url.Contains("{x}") || !url.Contains("{y}"))
        {
            Outcome.Set(_warning.Show("URL without {z}, {x} and {y}"), out success, out errorMessage);
            return null;
        }
        int size = tileSize >= 512 ? 512 : 256;
        int zoom = Math.Clamp(maxZoom, 0, 22);
        var key = $"{url}\n{encoding}\n{attribution}\n{size}\n{zoom}\n{cache.Key}";
        if (!_sources.TryGetValue(key, out var source))
            _sources[key] = source = GlobeTerrain.Create(url, encoding, size, zoom, attribution, cache);
        source.Exaggeration = Math.Max(0, exaggeration);
        source.Enabled = enabled;
        Outcome.Set(_warning.Show(enabled ? source.Errors.Recent : ""), out success, out errorMessage);
        return source;
    }
}
