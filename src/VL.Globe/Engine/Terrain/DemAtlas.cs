using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Stride.Graphics;

namespace VL.Globe.Engine.Terrain;

// The DEM tiles on the GPU (ROADMAP 0.2 step 1.2): one Texture2DArray, a 258 x 258 R32_Float slice a tile,
// so every draw finds its heights by a slice index in its GvDraws element and a pass stays one Apply (4g:
// at 4000-6000 draws a texture bound a draw would be an Apply a draw). Slots are given on the main thread,
// their floats copied there and uploaded in the render thread's Draw (Flush), before the frame's items.
internal sealed class DemAtlas : IDisposable
{
    public const int Capacity = 256;
    readonly GraphicsDevice _device;
    Texture? _texture;
    readonly Dictionary<TileKey, Slot> _slots = new();
    readonly TileKey?[] _bySlot = new TileKey?[Capacity];
    readonly ConcurrentQueue<(int slot, float[] heights)> _pending = new();

    sealed class Slot { public int Index, Version = -1, LastUsed; }

    public DemAtlas(GraphicsDevice device) => _device = device;

    public Texture Texture => _texture ??= Texture.New2D(_device, DemTile.Stride, DemTile.Stride, PixelFormat.R32_Float,
        TextureFlags.ShaderResource, Capacity);

    public int Uploads { get; private set; }

    /// <summary>The slice a DEM tile is drawn from this frame, its heights queued when new or changed; -1 when every slot is in use.</summary>
    public int SlotOf(DemTile tile, int frame)
    {
        _ = Texture;
        if (!_slots.TryGetValue(tile.Key, out var slot))
        {
            int index = FreeSlot(frame);
            if (index < 0) return -1;
            if (_bySlot[index] is { } old) _slots.Remove(old);
            _bySlot[index] = tile.Key;
            _slots[tile.Key] = slot = new Slot { Index = index };
        }
        slot.LastUsed = frame;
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
        for (int i = 0; i < Capacity; i++)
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

    public void Dispose() => _texture?.Dispose();
}
