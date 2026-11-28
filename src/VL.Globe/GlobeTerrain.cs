using System;
using System.IO;
using BruTile.Cache;
using BruTile.Predefined;
using BruTile.Web;
using VL.Globe.Engine.Terrain;

namespace VL.Globe;

// Terrain (ROADMAP 0.2, docs/RESEARCH-TERRAIN.md): not a layer - an input of its own on Globe, as every
// engine keeps it apart (MapLibre's setTerrain, Cesium's terrainProvider). A value made by a node that holds
// the HTTP client, as the tile layers are.

/// <summary>Where a globe's heights come from: an XYZ server of DEM images, how they encode metres, its credit.</summary>
public sealed class GlobeTerrain
{
    internal GlobeTerrain(HttpTileSource http, DemEncoding encoding, int tileSize, int maxZoom, string attribution, string cacheFolder)
    {
        Http = http;
        Encoding = encoding;
        TileSize = tileSize;
        MaxZoom = maxZoom;
        Attribution = attribution;
        CacheFolder = cacheFolder;
    }

    internal HttpTileSource Http { get; }
    internal DemEncoding Encoding { get; }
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

    internal static GlobeTerrain Create(string url, DemEncoding encoding, int tileSize, int maxZoom, string attribution, GlobeTileCache? cache = null)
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
        => Create(MapterhornUrl, DemEncoding.Terrarium, 512, 17, MapterhornAttribution, cache);
}
