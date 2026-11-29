using System;
using System.Collections.Generic;
using System.Linq;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Buffer = Stride.Graphics.Buffer;

namespace VL.Globe;

// The Globe node's tiles: the sphere's surface, cut by the zoom the camera earns - its shape (camera-relative,
// segments by zoom, caps to the poles), its depth (the scene's entities and the buildings' shadows are tested
// against it) and the Background colour. Nothing else: every layer, OSM's tiles included, is drawn on it by the
// GPU (ROADMAP 6c step 3, the user: "地球globe就是蓝色的球就结束"). Built on the main thread, a few a frame, evicted.
public sealed partial class GlobeNode
{
    sealed class Slot
    {
        public required Entity Entity;
        public required Buffer Vertices;
        public required Buffer Indices;
        public required D3 Centre;       // on the unit sphere, in double: the vertices are offsets from it
        public required ModelComponent Model;
        public int LastUsed;
        public Built With;
        public void Dispose() { Vertices.Dispose(); Indices.Dispose(); }
    }

    // what a tile's mesh was built on (ROADMAP 0.2): the sphere, or the terrain with this DEM tile at this version
    internal readonly record struct Built(bool Terrain, DemTile? Dem, int DemVersion, float Exaggeration = 1);

    // Terrain this frame: what the GPU's layers are raised by (GpuVectorTiles.Terrain), the same TerrainTiles
    TerrainTiles? _terrainTiles;
    readonly List<(Buffer buffer, int frame)> _retiredBuffers = new();
    const int MaxRemeshedPerFrame = 16;

    Built BuiltFor(TileKey key)
    {
        if (_terrainTiles is not { } t) return new Built(false, null, 0);
        var dem = t.For(key);
        return new Built(true, dem, dem?.Version ?? 0, t.Source.Exaggeration);
    }

    // The DEM tile the opaque tile drawn under a square was built with - the square's own, a stand-in's, or the
    // shown tile it lies in (a finer square cross-fading out over a coarser tile); the GPU's layers take that one
    // (GpuVectorTiles.DemOf). None drawn there yet: the terrain's own choice.
    DemTile? DemUnder(TileKey square)
    {
        for (var a = square; ; a = a.Parent)
        {
            if (_standIns.TryGetValue(a, out var si)) return si.With.Terrain ? si.With.Dem : null;
            if (_shown.Contains(a) && _loaded.TryGetValue(a, out var s)) return s.With.Terrain ? s.With.Dem : null;
            if (a.Zoom == 0) return _terrainTiles?.For(square);
        }
    }

    // a vector tile's cell (GpuVectorTiles.DemTableOf): the DEM of the shown tile it lies in; a cell holding finer
    // shown tiles has none of its own here - null, and the finest DEM at the cell is taken
    (DemTile? Dem, int GroundZoom) DemOfCell(TileKey cell)
    {
        for (var a = cell; ; a = a.Parent)
        {
            if (_standIns.TryGetValue(a, out var si)) return (si.With.Dem, a.Zoom);
            if (_shown.Contains(a) && _loaded.TryGetValue(a, out var s)) return (s.With.Dem, a.Zoom);
            if (a.Zoom == 0) return (null, -1);
        }
    }

    // The globe tile drawn under a square: a stand-in, or the shown tile it lies in (GpuVectorTiles.GroundOf)
    TileKey GroundUnder(TileKey square)
    {
        for (var a = square; ; a = a.Parent)
        {
            if (_standIns.ContainsKey(a) || _shown.Contains(a) && _loaded.ContainsKey(a)) return a;
            if (a.Zoom == 0) return square;
        }
    }

    // a mesh whose terrain is no longer the one the GPU's layers use for its square
    bool Stale(TileKey key, Built with) => BuiltFor(key) != with;

    // rebuilds in place what is drawn and stale, a few a frame; the old buffers kept a few frames (a Draw may still use them)
    void Remesh()
    {
        if (_device is null) return;
        int done = 0;
        foreach (var t in _shown)
        {
            if (done >= MaxRemeshedPerFrame) break;
            if (!_loaded.TryGetValue(t, out var s) || !Stale(t, s.With)) continue;
            var (vb, ib, mesh, _, with) = BuildMesh(_device, t);
            Swap(s.Model, mesh, s.Vertices, s.Indices);
            s.Vertices = vb; s.Indices = ib; s.With = with;
            done++;
        }
        foreach (var (square, si) in _standIns)
        {
            if (done >= MaxRemeshedPerFrame) break;
            if (!Stale(square, si.With)) continue;
            var (vb, ib, mesh, _, with) = BuildMesh(_device, square);
            Swap(si.Model, mesh, si.Vertices, si.Indices);
            si.Vertices = vb; si.Indices = ib; si.With = with;
            done++;
        }
    }

    void Swap(ModelComponent component, Mesh mesh, Buffer oldVertices, Buffer oldIndices)
    {
        // a new Model, not the old one's Meshes[0] replaced: Stride's render objects follow ModelComponent.Model
        // by identity, and a mesh swapped inside it went on being drawn from the old (flat) buffers - in vvvv the
        // raster layers' skirts showed as walls over the tiles that were never raised (2026-11-28)
        var old = component.Model;
        var model = new global::Stride.Rendering.Model { mesh };
        foreach (var m in old.Materials) model.Materials.Add(m);
        model.BoundingBox = mesh.BoundingBox;
        model.BoundingSphere = mesh.BoundingSphere;
        component.Model = model;
        _retiredBuffers.Add((oldVertices, _frame));
        _retiredBuffers.Add((oldIndices, _frame));
    }

    const int MaxCreatedPerFrame = 8;
    // as many as the view wants five times over (CacheSize); a tile under terrain ~200 KB, else ~5 KB
    int _maxSlots = 600;
    const int KeepZoom = 3;

    int _created;

    // One material for every tile and stand-in: the Background colour as a 1x1 sRGB texture (an emissive
    // ComputeColor drew black in vvvv, 2026-11-20). Emissive only: the colour reads the same in any scene.
    Material? _plain;
    Texture? _plainTexture;
    Color4 _plainColor;

    Material Plain(GraphicsDevice device, Color4 color)
    {
        if (_plain is not null && color == _plainColor) return _plain;
        var old = _plainTexture;
        _plainTexture = Texture.New2D(device, 1, 1, PixelFormat.R8G8B8A8_UNorm_SRgb, new[] { (Color)color });
        _plain = Material.New(device, new MaterialDescriptor
        {
            Attributes = { Emissive = new MaterialEmissiveMapFeature(new ComputeTextureColor(_plainTexture)), CullMode = CullMode.None },
        });
        _plainColor = color;
        foreach (var s in _loaded.Values) s.Model.Materials[0] = _plain;
        foreach (var si in _standIns.Values) si.Model.Materials[0] = _plain;
        if (old is not null) _retiredTextures.Add((old, _frame));   // a frame may still draw with it
        return _plain;
    }
    readonly List<(Texture texture, int frame)> _retiredTextures = new();

    Slot Build(GraphicsDevice device, TileKey key, Color4 color)
    {
        var (vb, ib, mesh, tileCentre, with) = BuildMesh(device, key);
        var (entity, modelComponent) = MakeEntity(key, mesh, Plain(device, color), tileCentre);
        return new Slot { Entity = entity, Vertices = vb, Indices = ib, Centre = tileCentre, Model = modelComponent, LastUsed = _frame, With = with };
    }

    (Entity, ModelComponent) MakeEntity(TileKey key, Mesh mesh, Material material, D3 centre)
    {
        var model = new global::Stride.Rendering.Model { mesh };   // inside namespace VL, "Model" and "Stride" bind to VL.*
        model.Materials.Add(new MaterialInstance(material));
        model.BoundingBox = mesh.BoundingBox;
        model.BoundingSphere = mesh.BoundingSphere;
        var modelComponent = new ModelComponent(model);
        var entity = new Entity(key.ToString()) { modelComponent };
        entity.Transform.Scale = new Vector3(_radius);
        entity.Transform.Position = TileGeometry.Translation(centre, _radius, _relativeEye);
        return (entity, modelComponent);
    }

    (Buffer vb, Buffer ib, Mesh mesh, D3 centre, Built with) BuildMesh(GraphicsDevice device, TileKey key)
    {
        var with = BuiltFor(key);
        // under terrain the GPU's Elevation for this square, in C# (TerrainTiles.HeightOf): the layers drawn on it meet it
        var height = with.Terrain ? _terrainTiles!.HeightOf(key, with.Dem) : null;
        var (tileCentre, offsets, normals, uv) = TileGeometry.RelativeVertices(key, height, GpuVectorTiles.SkirtMetres(key));
        var vertices = new VertexPositionNormalTexture[offsets.Length];
        for (int i = 0; i < offsets.Length; i++) vertices[i] = new VertexPositionNormalTexture(offsets[i], normals[i], uv[i]);
        var vb = Buffer.Vertex.New(device, vertices, GraphicsResourceUsage.Immutable);
        var indices = TileGeometry.IndicesFor(key, with.Terrain);
        var ib = Buffer.Index.New(device, indices, GraphicsResourceUsage.Immutable);

        var (boundsCentre, r) = TileGeometry.Bounds(key, with.Dem is { } d ? Math.Max(Math.Abs(d.Max), Math.Abs(d.Min)) * _terrainTiles!.Source.Exaggeration : 0);
        var centre = (new D3(boundsCentre.X, boundsCentre.Y, boundsCentre.Z) - tileCentre).ToVector3();   // in the mesh's own space
        var mesh = new Mesh
        {
            Draw = new MeshDraw
            {
                PrimitiveType = PrimitiveType.TriangleList,
                DrawCount = indices.Length,
                IndexBuffer = new IndexBufferBinding(ib, false, indices.Length),
                VertexBuffers = new[] { new VertexBufferBinding(vb, VertexPositionNormalTexture.Layout, vertices.Length) },
            },
            MaterialIndex = 0,
            BoundingBox = new BoundingBox(centre - new Vector3(r), centre + new Vector3(r)),
            BoundingSphere = new BoundingSphere(centre, r),
        };
        return (vb, ib, mesh, tileCentre, with);
    }

    void Evict()
    {
        foreach (var r in _retiredTextures.Where(r => _frame - r.frame > 2).ToList()) { r.texture.Dispose(); _retiredTextures.Remove(r); }
        _retiredBuffers.RemoveAll(r => { if (_frame - r.frame <= 3) return false; r.buffer.Dispose(); return true; });
        if (_loaded.Count <= _maxSlots) return;
        // Zoom 3 and coarser are never evicted: at most 85 tiles, and the stand-ins of last resort.
        var borrowed = _standIns.Values.Select(si => si.From).ToHashSet();
        foreach (var (k, s) in _loaded.Where(kv => kv.Key.Zoom > KeepZoom && !_shown.Contains(kv.Key) && !borrowed.Contains(kv.Key)).OrderBy(kv => kv.Value.LastUsed).Take(_loaded.Count - _maxSlots).ToList())
        {
            s.Dispose();
            _loaded.Remove(k);
        }
    }

    void Reset()
    {
        foreach (var t in _shown) if (_loaded.TryGetValue(t, out var s)) _root.Transform.Children.Remove(s.Entity.Transform);
        _shown.Clear();
        foreach (var s in _loaded.Values) s.Dispose();
        _loaded.Clear();
        _failed.Clear();
        foreach (var si in _standIns.Values) { _root.Transform.Children.Remove(si.Entity.Transform); si.Dispose(); }
        _standIns.Clear();
        _failedCount = 0;
        _lastError = "";
    }
}
