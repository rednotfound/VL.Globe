using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Stride.Graphics;

namespace VL.Globe.Engine.Terrain;

// The DEM tiles on the GPU (ROADMAP 0.2 step 1.2): one Texture2DArray, a 258 x 258 R32_Float slice a tile,
// so every draw finds its heights by a slice index in its GvDraws element and a pass stays one Apply (4g:
// at 4000-6000 draws a texture bound a draw would be an Apply a draw). Slots are given on the main thread,
// their floats copied there and uploaded in the render thread's Draw (Flush), before the frame's items.
// It grows when the view needs more slices than it has (a fixed 256 left the rest of a 298-tile view flat, its
// edges flickering - the user, 2026-11-29), doubling up to 1024 (272 MB); the old texture is released two frames on.
internal sealed class DemAtlas : IDisposable
{
    public const int MaxCapacity = 1024;
    int _capacity = 128;
    readonly GraphicsDevice _device;
    Texture? _texture;
    // by source and tile: terrain's DEM and a hillshade's own may both hold a tile of one key (DESIGN-HILLSHADE)
    readonly Dictionary<(int pyramid, TileKey key), Slot> _slots = new();
    (int pyramid, TileKey key)?[] _bySlot = new (int, TileKey)?[128];
    readonly ConcurrentQueue<(int slot, float[] heights)> _pending = new();
    readonly List<(Texture texture, int frame)> _retired = new();

    sealed class Slot { public int Index, Version = -1, LastUsed; }

    public DemAtlas(GraphicsDevice device) => _device = device;

    public int Capacity => _capacity;

    public Texture Texture => _texture ??= Texture.New2D(_device, DemTile.Stride, DemTile.Stride, PixelFormat.R32_Float,
        TextureFlags.ShaderResource, _capacity);

    // twice the slices; every tile in a slot is uploaded again when next drawn (its version forgotten)
    bool Grow(int frame)
    {
        if (_capacity >= MaxCapacity) return false;
        _capacity = Math.Min(MaxCapacity, _capacity * 2);
        Array.Resize(ref _bySlot, _capacity);
        if (_texture is not null) _retired.Add((_texture, frame));
        _texture = null;
        foreach (var s in _slots.Values) s.Version = -1;
        return true;
    }

    public int Uploads { get; private set; }

    /// <summary>The slice a DEM tile is drawn from this frame, its heights queued when new or changed; -1 when every slot is in use.</summary>
    public int SlotOf(DemTile tile, int frame)
    {
        _ = Texture;
        var id = (tile.Pyramid, tile.Key);
        if (!_slots.TryGetValue(id, out var slot))
        {
            int index = FreeSlot(frame);
            if (index < 0 && Grow(frame)) index = FreeSlot(frame);
            if (index < 0) return -1;
            if (_bySlot[index] is { } old) _slots.Remove(old);
            _bySlot[index] = id;
            _slots[id] = slot = new Slot { Index = index };
        }
        slot.LastUsed = frame;
        _ = Texture;
        _retired.RemoveAll(r => { if (frame - r.frame <= 2) return false; r.texture.Dispose(); return true; });
        if (slot.Version != tile.Version)
        {
            slot.Version = tile.Version;
            _pending.Enqueue((slot.Index, (float[])tile.Heights.Clone()));
        }
        return slot.Index;
    }

    // an empty slot, else the least recently used - never one drawn in the last two frames (a Draw of the
    // frame before may still be running with it)
    int FreeSlot(int frame)
    {
        int best = -1, bestUsed = int.MaxValue;
        for (int i = 0; i < _capacity; i++)
        {
            if (_bySlot[i] is not { } key) return i;
            var used = _slots[key].LastUsed;
            if (used < frame - 2 && used < bestUsed) { best = i; bestUsed = used; }
        }
        return best;
    }

    /// <summary>Uploads the slices queued since the last call (the render thread, before drawing).</summary>
    public void Flush(CommandList commandList)
    {
        if (_texture is null) return;
        while (_pending.TryDequeue(out var p))
        {
            _texture.SetData(commandList, p.heights, p.slot);
            Uploads++;
        }
    }

    public void Dispose()
    {
        _texture?.Dispose();
        foreach (var r in _retired) r.texture.Dispose();
        _retired.Clear();
    }
}
