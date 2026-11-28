using System;
using Stride.Engine;

namespace VL.Globe;

// Terrain and the camera (ROADMAP 0.2 step 1.4; the whole of it is step 3): the ground under a GlobeCamera's eye
// and under the centre of its view, written into its GlobeView - its floor and near plane are then above the
// ground, not the sphere. Cesium keeps its camera above the terrain the same way, from the scene each frame
// (ScreenSpaceCameraController.adjustHeightForTerrain). Raised at once when the ground comes up under it, never
// lowered: the camera does not sink by itself when a finer DEM arrives.
public sealed partial class GlobeNode
{
    void FollowTheGround(Entity? camera)
    {
        if (camera?.Get<GlobeCameraFrame>() is not { View: { } view } frame) return;
        if (_terrainTiles is not { } terrain) { view.Ground = 0; return; }
        double exaggeration = terrain.Source.Exaggeration;
        double At(D3 p)
        {
            double lon = Math.Atan2(p.X, p.Z) * 180 / Math.PI, lat = Math.Asin(Math.Clamp(p.Y / Math.Max(p.Length, 1e-12), -1, 1)) * 180 / Math.PI;
            return terrain.Pyramid.HeightAt(lon, lat, 22) * exaggeration;   // the finest DEM delivered there
        }
        view.Ground = Math.Max(At(frame.Eye), At(GlobeView.Unit(view.Longitude, view.Latitude)));
        if (view.Height < view.Floor()) view.SetHeight(view.Height);
    }
}
