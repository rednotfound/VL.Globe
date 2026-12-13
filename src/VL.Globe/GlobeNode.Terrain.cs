using System;
using Microsoft.Extensions.Logging;
using Stride.Engine;

namespace VL.Globe;

// Terrain and the camera (ROADMAP 0.2 step 1.4; the whole of it is step 3): the ground under a GlobeCamera's eye
// and under the centre of its view, written into its GlobeView - its floor and near plane are then above the
// ground, not the sphere. Cesium keeps its camera above the terrain the same way, from the scene each frame
// (ScreenSpaceCameraController.adjustHeightForTerrain). Raised at once when the ground comes up under it, never
// lowered: the camera does not sink by itself when a finer DEM arrives.
public sealed partial class GlobeNode
{
    int _movesSeen;
    double _centreLogged;
    void FollowTheGround(Entity? camera)
    {
        if (camera?.Get<GlobeCameraFrame>() is not { View: { } view } frame) return;
        // at rest - no gesture or flight moved the view since the last frame - the centre settles onto the ground
        // under the middle of the screen, the eye kept (GlobeView.SettleOnGround); a movement holds it
        bool atRest = view.Moves == _movesSeen;
        _movesSeen = view.Moves;
        if (_terrainTiles is not { } terrain)
        {
            view.Ground = 0; view.GroundAt = null;
            if (atRest) view.SettleOnGround();   // back onto the sphere when the terrain went
            return;
        }
        double exaggeration = terrain.Source.Exaggeration;
        double At(D3 p)
        {
            double lon = Math.Atan2(p.X, p.Z) * 180 / Math.PI, lat = Math.Asin(Math.Clamp(p.Y / Math.Max(p.Length, 1e-12), -1, 1)) * 180 / Math.PI;
            return terrain.Pyramid.HeightAt(lon, lat, 22) * exaggeration;   // the finest DEM delivered there
        }
        var pyramid = terrain.Pyramid;
        view.GroundAt = (lon, lat) => pyramid.HeightAt(lon, lat, 22) * exaggeration;
        // in the log when the centre's ground changes by a metre or more: what the camera turns about, for a look in vvvv
        if (atRest && view.SettleOnGround() && Math.Abs(view.CenterElevation - _centreLogged) >= 1)
        {
            _centreLogged = view.CenterElevation;
            _logger.LogInformation("Globe camera: the centre settled on the ground at {Elevation:F0} m, {Height:F0} m from the eye, tilt {Tilt:F1}, heading {Heading:F1}",
                view.CenterElevation, view.Height, view.Tilt, view.Heading);
        }
        view.Ground = Math.Max(At(frame.Eye), At(GlobeView.Unit(view.Longitude, view.Latitude)));
        if (view.Height < view.Floor()) view.SetHeight(view.Height);
    }

    // the highest ground a tile may hold, metres: the DEM tile it is drawn with covers it, a tenth more for what a
    // coarse DEM averages away; TileSelector culls with it
    double Relief(TileKey tile)
        => _terrainTiles is { } t && t.Pyramid.Best(t.Want(tile)) is { } dem ? Math.Max(0, dem.Max) * 1.1 * t.Source.Exaggeration : 0;

    // into the log, once a second at most while it changes: how far the terrain has come, and how many levels
    // coarser than wanted the shown tiles' DEMs are (a stand-in far coarser than its neighbour shows as a wall)
    string _terrainLogged = "";
    double _terrainLoggedAt = -10;
    void LogTerrain(System.Collections.Generic.IReadOnlyCollection<TileKey> wanted)
    {
        if (_terrainTiles is not { } t || _clock.Elapsed.TotalSeconds - _terrainLoggedAt < 1) return;
        var levels = new System.Collections.Generic.SortedDictionary<int, int>();
        foreach (var w in wanted)
        {
            int behind = t.For(w) is { } dem ? t.Want(w).Zoom - dem.Key.Zoom : -1;
            levels[behind] = levels.TryGetValue(behind, out var n) ? n + 1 : 1;
        }
        var text = $"{t.Pyramid.Count} DEM tiles, {t.Loading} loading, {t.Requests} requests; levels behind: "
            + string.Join(" ", System.Linq.Enumerable.Select(levels, kv => kv.Key < 0 ? $"none {kv.Value}" : $"{kv.Key}:{kv.Value}"))
            + (t.LastError.Length > 0 ? "; last error " + t.LastError : "");
        if (text == _terrainLogged) return;
        _terrainLogged = text; _terrainLoggedAt = _clock.Elapsed.TotalSeconds;
        _logger.LogInformation("Globe terrain: {Terrain}", text);
    }
}
