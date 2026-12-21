using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VL.Core.Import;
using VLPath = VL.Lib.IO.Path;

namespace VL.Globe;

// The Style Editor as a node in the patch (2026-12-21, the user: "如果是一个 style editor，那么我们肯定要有一个 style
// editor 在这个界面里面，或者说节点名字就叫做 style editor"). Until then the editor was a window behind Ctrl+Shift+M that
// edited the file of the MapLibreStyle (File) node selected in the patch: nothing in a patch said it existed, and an
// empty Path was an error before anything could be done. Now:
//   StyleEditor --Output--> VectorTiles' Style, Open Editor opens the window on this node.
// With no file at Path it gives the default style, so the map draws at once; the first change writes the file - to
// Path, or, when Path names none, to a scratch file of this node's own under %TEMP% (kept until a Path is given: then
// it is copied there if that file does not exist yet).
//
// The window is VL.Globe.HDE.vl's editor extension (WindowFactory + SkiaWindow): Open Editor reaches it through
// StyleEditorRequests, a hidden node there. So the editor opens in vvvv's editor only, not in an exported program -
// a style is decided while patching. A WinForms window of our own would need net10.0-windows for the package.

/// <summary>A MapLibre style you edit in a window, for VectorTiles: its layers' visibility, colour, width and opacity.</summary>
/// <remarks>Press Open Editor. With no file at Path it starts from the default style; changes are written to Path. For the rest open the file in Maputnik, save, press Read.</remarks>
[ProcessNode(Name = "StyleEditor", Category = "Globe.Styles")]
public sealed class StyleEditorNode : IDisposable
{
    static readonly object Gate = new();
    static readonly List<StyleEditorNode> Live = new();
    static StyleEditorNode? _requested;

    MapLibreStyle? _style;
    string? _styleFile;
    bool _lastOpen, _lastRead;
    volatile bool _readRequested;
    readonly string _scratch;

    /// <summary>Makes the node.</summary>
    public StyleEditorNode(VL.Core.NodeContext nodeContext)
    {
        Id = nodeContext.Path.Stack.IsEmpty ? default : nodeContext.Path.Stack.Peek();
        DocumentName = DocumentNameOf(Id);
        _scratch = ScratchFileOf(Id.IsDefault ? Guid.NewGuid().ToString("N") : Id.ToString());
        FilePath = _scratch;
        lock (Gate) Live.Add(this);
    }

    // tests: a node in no document, its scratch file where the test says
    internal StyleEditorNode(string? scratch = null)
    {
        _scratch = scratch ?? ScratchFileOf(Guid.NewGuid().ToString("N"));
        FilePath = _scratch;
        lock (Gate) Live.Add(this);
    }

    internal VL.Core.UniqueId Id { get; }

    /// <summary>The document the node sits in, without its extension; null when unknown.</summary>
    internal string? DocumentName { get; }

    /// <summary>The file the window edits: Path's, or the node's scratch file when Path names none.</summary>
    internal string FilePath { get; private set; } = "";   // set to the scratch file in the constructors

    /// <summary>True while the edits go to the scratch file: nothing names a file to keep them in.</summary>
    internal bool IsScratch { get; private set; } = true;

    /// <summary>Reads the file again at the next frame, as a press of Read.</summary>
    internal void RequestRead() => _readRequested = true;

    internal bool IsAlive { get { lock (Gate) return Live.Contains(this); } }
    internal static StyleEditorNode? Find(VL.Core.UniqueId id) { lock (Gate) return Live.LastOrDefault(n => n.Id == id); }
    internal static StyleEditorNode? Latest { get { lock (Gate) return Live.LastOrDefault(); } }

    /// <summary>The node whose Open Editor was pressed last and not yet shown; taken once.</summary>
    internal static StyleEditorNode? TakeRequested() { lock (Gate) { var r = _requested; _requested = null; return r is not null && Live.Contains(r) ? r : null; } }

    /// <summary>Fires when an Open Editor is pressed: what the editor extension opens its window on.</summary>
    internal static readonly Broadcast Requests = new();

    static string ScratchFileOf(string key)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
        return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VL.Globe", "StyleEditor", hash + ".json");
    }

    static string? DocumentNameOf(VL.Core.UniqueId id)
    {
        if (id.IsDefault) return null;
        try
        {
            var path = VL.Core.AppHost.CurrentOrGlobal.GetDocumentPath(id);
            return string.IsNullOrWhiteSpace(path) ? null : System.IO.Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Removes the node.</summary>
    public void Dispose() { lock (Gate) { Live.Remove(this); if (_requested == this) _requested = null; } }

    // Read as MapLibreStyle (File)'s, on its rising edge; Open Editor too
    /// <param name="path">The style .json file the changes are written to; it is made when the first change is.</param>
    /// <param name="openEditor">Opens the Style Editor window on this node.</param>
    /// <param name="read">Reads the file again, as after Maputnik saved it.</param>
    [return: Pin(Name = "Output")]
    public MapLibreStyle Update(VLPath? path = null, bool openEditor = false, bool read = false)
    {
        var p = path?.Value ?? "";
        // an empty Path IOBox gives the document's folder: no file
        var named = p.Length == 0 || Directory.Exists(p) ? null : System.IO.Path.GetFullPath(p);
        if (named is not null && !File.Exists(named) && File.Exists(_scratch))
        {
            // the edits made before a Path was given go to it
            try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(named)!); File.Copy(_scratch, named); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        FilePath = named ?? _scratch;
        IsScratch = named is null;

        bool pressed = read && !_lastRead || _readRequested;
        _lastRead = read;
        _readRequested = false;
        if (openEditor && !_lastOpen)
        {
            lock (Gate) _requested = this;
            Requests.Fire();
        }
        _lastOpen = openEditor;

        if (!File.Exists(FilePath))
        {
            _styleFile = null;
            return _style = MapLibreStyleDefaultNode.Liberty;
        }
        if (pressed || _styleFile != FilePath)
        {
            _styleFile = FilePath;
            _style = new MapLibreStyle(FilePath);
        }
        return _style!;
    }

    /// <summary>An observable of presses, without a reactive library: each subscriber is told every press.</summary>
    internal sealed class Broadcast : IObservable<bool>
    {
        readonly List<IObserver<bool>> _observers = new();

        public IDisposable Subscribe(IObserver<bool> observer)
        {
            lock (_observers) _observers.Add(observer);
            // a press made before the editor extension listened (Open Editor on the patch's first frame) is not lost
            bool pending;
            lock (Gate) pending = _requested is not null;
            if (pending) observer.OnNext(true);
            return new Unsubscriber(this, observer);
        }

        internal void Fire()
        {
            IObserver<bool>[] now;
            lock (_observers) now = _observers.ToArray();
            foreach (var o in now) o.OnNext(true);
        }

        sealed class Unsubscriber(Broadcast owner, IObserver<bool> observer) : IDisposable
        {
            public void Dispose() { lock (owner._observers) owner._observers.Remove(observer); }
        }
    }
}

/// <summary>The presses of every StyleEditor's Open Editor. Used by the editor extension.</summary>
[ProcessNode(Name = "StyleEditorRequests", Category = "Globe.Styles")]
[Smell(VL.Core.SymbolSmell.Hidden)]
public sealed class StyleEditorRequestsNode
{
    /// <summary>Fires when a StyleEditor's Open Editor is pressed.</summary>
    [return: Pin(Name = "On Open")]
    public IObservable<bool> Update() => StyleEditorNode.Requests;
}
