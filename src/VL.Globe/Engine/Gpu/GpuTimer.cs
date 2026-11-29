using System;
using Stride.Graphics;

namespace VL.Globe.Engine.Gpu;

// The GPU's time, by timestamp queries (2026-11-29, the user: 17 fps standing still, 30 or 16 while turning; the perf
// line's CPU parts summed to 5 ms of 60): the vector draw from its first command to its last, and the time between two
// frames' first commands - the GPU's whole frame when the GPU is what holds the frame back. Read four frames late, so
// the CPU never waits for the GPU.
internal sealed class GpuTimer : IDisposable
{
    const int Depth = 4;
    readonly QueryPool?[] _pools = new QueryPool?[Depth];
    readonly bool[] _pending = new bool[Depth];
    readonly long[] _data = new long[2];
    int _frame;
    long _lastStart = -1;
    double _oursSum, _oursMax, _periodSum, _periodMax;
    int _ours, _periods;
    bool _failed;

    /// <summary>Before the draw's first command: reads back the oldest frame, then stamps this one's start.</summary>
    public void Begin(CommandList commandList, GraphicsDevice device)
    {
        if (_failed) return;
        try
        {
            int i = _frame % Depth;
            var pool = _pools[i] ??= QueryPool.New(device, QueryType.Timestamp, 2);
            if (_pending[i] && pool.TryGetData(_data) && device.TimestampFrequency > 0)
            {
                double f = device.TimestampFrequency / 1000.0;
                double ours = (_data[1] - _data[0]) / f;
                if (ours >= 0 && ours < 1000) { _oursSum += ours; _oursMax = Math.Max(_oursMax, ours); _ours++; }
                if (_lastStart >= 0)
                {
                    double period = (_data[0] - _lastStart) / f;
                    if (period > 0 && period < 1000) { _periodSum += period; _periodMax = Math.Max(_periodMax, period); _periods++; }
                }
                _lastStart = _data[0];
            }
            _pending[i] = false;
            commandList.WriteTimestamp(pool, 0);
        }
        catch (Exception) { _failed = true; }
    }

    /// <summary>After the draw's last command.</summary>
    public void End(CommandList commandList)
    {
        if (_failed) return;
        int i = _frame % Depth;
        if (_pools[i] is not { } pool) return;
        try { commandList.WriteTimestamp(pool, 1); _pending[i] = true; }
        catch (Exception) { _failed = true; }
        _frame++;
    }

    /// <summary>The last second: the vector draw's GPU time and the GPU's frame, mean/max ms; then starts over.</summary>
    public string Take()
    {
        if (_failed) return "gpu timer unavailable";
        if (_ours == 0) return "gpu -";
        var s = $"gpu vectors {_oursSum / _ours:F1}/{_oursMax:F1}, gpu frame {(_periods == 0 ? 0 : _periodSum / _periods):F1}/{_periodMax:F1} ms (mean/max)";
        _oursSum = _oursMax = _periodSum = _periodMax = 0; _ours = _periods = 0;
        return s;
    }

    public void Dispose()
    {
        foreach (var p in _pools) p?.Dispose();
    }
}
