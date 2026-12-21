using System;
using VL.Core;
using VL.Lang;

namespace VL.Globe;

// The last two outputs of every node that can fail: Success and Error Message - vvvv's own pair (CoreLib's
// Try... nodes; 315 Success and 48 Error Message output pins in vvvv 8.0's packs, 21 Status), as VL.Mapsui
// since 2026-12-09. VL.Globe had a Status string until 2026-12-17 (docs/DESIGN-NODES-2.md).
//
// An error is ONE short fact, never advice (that is in the /// remarks and the help patch). Off is not a
// failure, and neither is nothing connected.
//
// And the same fact ON THE NODE, as a warning in the editor: a user who dropped VectorTiles with no style saw
// one blue window and no word anywhere (2026-12-17) - the only word was an output nobody had connected. vvvv's
// own nodes put such things on themselves (VL.Stride's components: "should only be connected to one Entity").
internal static class Outcome
{
    /// <summary>Success and Error Message from an error, null or empty meaning none.</summary>
    internal static void Set(string? error, out bool success, out string errorMessage)
    {
        errorMessage = error ?? "";
        success = errorMessage.Length == 0;
    }
}

/// <summary>A process node's current error as a warning on the node in the editor; replaced only when it changes.</summary>
internal sealed class NodeWarning : IDisposable
{
    readonly NodeContext? _context;
    IDisposable? _message;
    string _text = "";

    internal NodeWarning(NodeContext? context) => _context = context;

    /// <summary>Shows the text as a warning, or clears it when empty; returns it.</summary>
    internal string Show(string? text)
    {
        text ??= "";
        if (text == _text) return text;
        _text = text;
        _message?.Dispose();
        _message = null;
        // includeAncestors: also on the patched node that holds this one (Globe inside GlobeWindow), as vvvv's
        // MaterialExtensions do. No context (a test) shows nothing.
        if (text.Length > 0 && _context is not null)
            try { _message = _context.AddPersistentMessage(MessageSeverity.Warning, text, true); }
            catch (Exception) { /* outside vvvv's runtime there is no session to show it in */ }
        return text;
    }

    public void Dispose() { _message?.Dispose(); _message = null; }
}

/// <summary>A fetching source's last failure, kept for 10 seconds: written by the engine's workers, read by the node for Error Message.</summary>
internal sealed class RecentError
{
    volatile string _text = "";
    long _at;

    internal void Report(string text) { _text = text; System.Threading.Interlocked.Exchange(ref _at, Environment.TickCount64); }

    // 2026-12-21: a tile the server does not have (404) is an answer, not a failure - Mapterhorn's fine levels stop where
    // its sources do, and the ask moves one level up. BruTile's HttpTileSource throws it (HttpClient.GetByteArrayAsync);
    // reported, it turned Mapterhorn yellow for ten seconds at every start (the user, Hong Kong). VectorTileService
    // already took a 404 as an empty tile.
    /// <summary>True when the task failed only because the server has no such tile (404 or 204).</summary>
    internal static bool IsMissingTile(AggregateException? x)
        => x?.InnerException is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.NoContent };

    /// <summary>The failure of the last 10 seconds; empty when none. A source that recovers clears by itself.</summary>
    internal string Recent
    {
        get
        {
            var at = System.Threading.Interlocked.Read(ref _at);
            return at != 0 && Environment.TickCount64 - at < 10_000 ? _text : "";
        }
    }
}
