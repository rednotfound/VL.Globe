using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;
using Stride.Core.Mathematics;
using VL.Globe.Engine.Styling;
using VL.Globe.Engine.VectorTiles;
using VL.Lib.IO;
using VL.Lib.IO.Notifications;
using VL.Skia;

namespace VL.Globe;

// The canvas of the Style Editor window (2026-12-17, docs/DESIGN-STYLE-EDITOR.md step 2): the layers of the
// style file behind the MapLibreStyle (File) node selected in the patch, each to show or hide, recolour,
// widen or fade. Every change is written to the file at once (StyleFileSession) and the node is asked to
// read it again, so the globe shows it; the file is the same one Maputnik opens for everything else.
//
//   top bar     Undo · Redo | the file, its document
//   left        the layers in drawing order: visible box, colour swatch, id, type; typing filters
//   right       the selected layer: Visible, Colour (saturation/value square, hue, alpha), Width, Opacity
//   status bar  what can be done now, or what just went wrong
//
// A drag in the colour picker or a slider is previewed in the panel and written when the mouse is released:
// one release, one undo step, one reload of the style.
internal sealed class StyleEditorLayer : ILayer
{
    static readonly SKColor Background = new(0x1e, 0x1e, 0x1e);
    static readonly SKColor Panel = new(0x25, 0x25, 0x26);
    static readonly SKColor Line = new(0x3c, 0x3c, 0x3c);
    static readonly SKColor Text = new(0xe6, 0xe6, 0xe6);
    static readonly SKColor Dim = new(0x9a, 0x9a, 0x9a);
    static readonly SKColor Accent = new(0x33, 0x88, 0xff);
    static readonly SKColor Hover = new(0x2f, 0x2f, 0x33);
    static readonly SKColor Selected = new(0x09, 0x47, 0x71);
    static readonly SKTypeface Face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;

    const float TopBar = 34, FilterRow = 28, RowHeight = 22, StatusHeight = 24;

    MapLibreStyleFileNode? _target;
    StyleFileSession? _session;
    string? _sessionPath;
    long _lastDiskCheck;
    Vector2 _size;
    float _s = 1;           // the window's scaling
    Vector2 _mouse;
    float _scroll;          // pixels into the list
    string _filter = "";
    string? _selectedId;
    string? _note;          // the last outcome, until the next press

    // a drag in progress: what is dragged, and the value shown until release
    enum Drag { None, SatVal, Hue, Alpha, Width, Opacity }
    Drag _drag;
    double _hue, _sat, _val, _alpha = 1;
    double _dragWidth, _dragOpacity;
    string? _pickerFor;     // the layer whose colour _hue.._alpha hold

    // hit areas, rebuilt by every Render
    readonly List<(SKRect Rect, Action Press, string Hint)> _buttons = new();
    SKRect _list, _satVal, _hueBar, _alphaBar, _widthBar, _opacityBar;

    public MapLibreStyleFileNode? Target { get => _target; set => _target = value; }

    public RectangleF? Bounds => null;

    StyleLayerInfo? SelectedLayer => _session?.Layers.FirstOrDefault(l => l.Id == _selectedId);

    IReadOnlyList<StyleLayerInfo> Visible
        => _session is null ? Array.Empty<StyleLayerInfo>()
            : _filter.Length == 0 ? _session.Layers
            : _session.Layers.Where(l => l.Id.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || l.Type.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || (l.SourceLayer?.Contains(_filter, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

    /// <summary>The window's title: the file and the document of the node.</summary>
    public string Title
        => _target?.FilePath is { } path
            ? "Style Editor · " + System.IO.Path.GetFileName(path) + (_target.DocumentName is { } doc ? " · " + doc : "")
            : "Style Editor";

    // ---- the model --------------------------------------------------------------------------

    void Sync()
    {
        var path = _target is { IsAlive: true } t ? t.FilePath : null;
        if (path != _sessionPath)
        {
            _sessionPath = path;
            _session = path is null ? null : new StyleFileSession(path);
            _scroll = 0;
            _pickerFor = null;
            if (_session is not null && SelectedLayer is null) _selectedId = null;
        }
        // Maputnik (or anyone) saved the file: take it as it is, twice a second at most
        var now = Environment.TickCount64;
        if (_session is not null && _drag == Drag.None && now - _lastDiskCheck > 500)
        {
            _lastDiskCheck = now;
            if (_session.ChangedOnDisk())
            {
                _session.Reload();
                _pickerFor = null;
                _note = _session.Problem is null ? "read again: the file changed on disk" : null;
            }
        }
    }

    void Apply(Engine.VectorTiles.StyleEdit edit)
    {
        if (_session is null) return;
        var problem = _session.Apply(edit);
        _note = problem.Length > 0 ? problem : null;
        _target?.RequestRead();
    }

    void Undo() { if (_session is { CanUndo: true }) { _session.Undo(); _pickerFor = null; _target?.RequestRead(); } }
    void Redo() { if (_session is { CanRedo: true }) { _session.Redo(); _pickerFor = null; _target?.RequestRead(); } }

    // ---- drawing ----------------------------------------------------------------------------

    public void Render(CallerInfo caller)
    {
        var canvas = caller.Canvas;
        var viewport = caller.ViewportBounds;
        _size = new Vector2(viewport.Width, viewport.Height);
        _s = Math.Max(1f, caller.Scaling);
        Sync();
        _buttons.Clear();

        canvas.Save();
        canvas.ResetMatrix();
        canvas.Translate(viewport.Left, viewport.Top);
        canvas.ClipRect(new SKRect(0, 0, _size.X, _size.Y));
        canvas.Clear(Background);

        DrawTopBar(canvas);
        string hint;
        if (_target is null)
            hint = Empty(canvas, "Select a MapLibreStyle (File) node in a patch.",
                "To change the default style, give MapLibreStyle (File) the path of a new .json file: it can be made from the default here.");
        else if (_session is null)
            hint = Empty(canvas, "The selected MapLibreStyle (File) has no file on Path.", "Give it the path of a style .json, or of a new one.");
        else if (_session.Problem is { } problem)
            hint = Missing(canvas, problem);
        else
        {
            DrawFilter(canvas);
            DrawList(canvas);
            DrawDetail(canvas);
            hint = _drag != Drag.None ? "release to write it to the file"
                : SelectedLayer is null ? "click a layer; type to filter; Ctrl+Z undoes"
                : "changes are written to the file at once; Maputnik opens the same file for the rest";
        }
        var hovered = _buttons.FirstOrDefault(b => b.Rect.Contains(_mouse.X, _mouse.Y));
        DrawStatus(canvas, _note ?? (hovered.Hint is { Length: > 0 } h ? h : hint));
        canvas.Restore();
    }

    SKPaint TextPaint(SKColor colour, float size, bool bold = false) => new()
    {
        Color = colour, TextSize = size * _s, IsAntialias = true,
        Typeface = bold ? SKTypeface.FromFamilyName(Face.FamilyName, SKFontStyle.Bold) : Face,
    };

    void DrawTopBar(SKCanvas canvas)
    {
        using var back = new SKPaint { Color = Panel };
        canvas.DrawRect(0, 0, _size.X, TopBar * _s, back);
        float x = 8 * _s;
        x = Button(canvas, x, 5 * _s, "Undo", "Ctrl+Z", _session is { CanUndo: true }, Undo, "undo the last change, in the file too");
        x = Button(canvas, x + 4 * _s, 5 * _s, "Redo", "Ctrl+Y", _session is { CanRedo: true }, Redo, "redo the change undone");
        using var title = TextPaint(Dim, 12);
        var text = _target?.FilePath ?? "";
        if (_target?.DocumentName is { } doc) text += "   ·   " + doc;
        canvas.DrawText(Ellipsis(text, title, _size.X - x - 20 * _s), x + 14 * _s, TopBar * _s / 2 + 4 * _s, title);
    }

    float Button(SKCanvas canvas, float x, float y, string label, string key, bool enabled, Action press, string hint, bool primary = false)
    {
        using var text = TextPaint(enabled ? Text : Dim.WithAlpha(110), 12);
        using var keyText = TextPaint(Dim.WithAlpha(enabled ? (byte)200 : (byte)90), 10);
        var w = text.MeasureText(label) + (key.Length > 0 ? keyText.MeasureText(key) + 6 * _s : 0) + 18 * _s;
        var r = new SKRect(x, y, x + w, y + TopBar * _s - 10 * _s);
        var hot = enabled && r.Contains(_mouse.X, _mouse.Y);
        var colour = primary ? (hot ? Accent : Accent.WithAlpha(200)) : hot ? new SKColor(0x45, 0x45, 0x48) : new SKColor(0x33, 0x33, 0x36);
        using var fill = new SKPaint { Color = colour, IsAntialias = true };
        canvas.DrawRoundRect(r, 4 * _s, 4 * _s, fill);
        canvas.DrawText(label, x + 9 * _s, r.MidY + 4.5f * _s, text);
        if (key.Length > 0) canvas.DrawText(key, x + 15 * _s + text.MeasureText(label), r.MidY + 4 * _s, keyText);
        _buttons.Add((r, enabled ? press : () => { }, hint));
        return r.Right;
    }

    string Empty(SKCanvas canvas, string line1, string line2)
    {
        using var big = TextPaint(Text, 14);
        using var small = TextPaint(Dim, 12);
        canvas.DrawText(line1, 20 * _s, TopBar * _s + 40 * _s, big);
        canvas.DrawText(Ellipsis(line2, small, _size.X - 40 * _s), 20 * _s, TopBar * _s + 64 * _s, small);
        return "the window edits the style file of the MapLibreStyle (File) node selected last";
    }

    string Missing(SKCanvas canvas, string problem)
    {
        using var big = TextPaint(Text, 14);
        using var small = TextPaint(Dim, 12);
        canvas.DrawText(Ellipsis(_session!.Path, big, _size.X - 40 * _s), 20 * _s, TopBar * _s + 40 * _s, big);
        canvas.DrawText(problem, 20 * _s, TopBar * _s + 64 * _s, small);
        if (!_session.Exists)
        {
            var path = _session.Path;
            Button(canvas, 20 * _s, TopBar * _s + 80 * _s, "Create it from the default style", "", true, () =>
            {
                try
                {
                    StyleFileSession.CreateFromDefault(path);
                    _session.Reload();
                    _target?.RequestRead();
                    _note = "made from OpenFreeMap's Liberty, the style VectorTiles draws by default";
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _note = e.Message; }
            }, "writes OpenFreeMap's Liberty (VectorTiles' default) to this path", primary: true);
        }
        return "a style file to edit; the default style can be the start";
    }

    void DrawFilter(SKCanvas canvas)
    {
        var top = TopBar * _s;
        using var back = new SKPaint { Color = Background };
        canvas.DrawRect(0, top, ListWidth, FilterRow * _s, back);
        using var label = TextPaint(_filter.Length > 0 ? Text : Dim, 12);
        var shown = Visible.Count;
        var text = _filter.Length > 0 ? $"filter: {_filter}_" : "type to filter";
        canvas.DrawText(text, 10 * _s, top + 18 * _s, label);
        using var count = TextPaint(Dim, 11);
        var c = _filter.Length > 0 ? $"{shown} of {_session!.Layers.Count}" : $"{_session!.Layers.Count} layers";
        canvas.DrawText(c, ListWidth - count.MeasureText(c) - 10 * _s, top + 18 * _s, count);
    }

    float ListWidth => Math.Max(260 * _s, _size.X * 0.48f);

    void DrawList(SKCanvas canvas)
    {
        var top = (TopBar + FilterRow) * _s;
        _list = new SKRect(0, top, ListWidth, _size.Y - StatusHeight * _s);
        var rows = Visible;
        var row = RowHeight * _s;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, rows.Count * row - _list.Height));

        canvas.Save();
        canvas.ClipRect(_list);
        using var hover = new SKPaint { Color = Hover };
        using var selected = new SKPaint { Color = Selected };
        using var id = TextPaint(Text, 12);
        using var hidden = TextPaint(Dim.WithAlpha(150), 12);
        using var type = TextPaint(Dim, 10.5f);
        using var box = new SKPaint { Color = Dim, Style = SKPaintStyle.Stroke, StrokeWidth = _s, IsAntialias = true };
        using var tick = new SKPaint { Color = Text, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * _s, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        int first = (int)(_scroll / row);
        for (int i = first; i < rows.Count && i * row - _scroll < _list.Height; i++)
        {
            var l = rows[i];
            var y = _list.Top + i * row - _scroll;
            var r = new SKRect(0, y, _list.Right, y + row);
            if (l.Id == _selectedId) canvas.DrawRect(r, selected);
            else if (r.Contains(_mouse.X, _mouse.Y)) canvas.DrawRect(r, hover);

            var b = new SKRect(10 * _s, y + 5 * _s, 22 * _s, y + 17 * _s);
            canvas.DrawRoundRect(b, 2 * _s, 2 * _s, box);
            if (l.Visible)
            {
                using var p = new SKPath();
                p.MoveTo(b.Left + 2.5f * _s, b.MidY); p.LineTo(b.Left + 5 * _s, b.Bottom - 3 * _s); p.LineTo(b.Right - 2.5f * _s, b.Top + 3 * _s);
                canvas.DrawPath(p, tick);
            }
            var swatch = new SKRect(30 * _s, y + 4 * _s, 44 * _s, y + 18 * _s);
            DrawSwatch(canvas, swatch, Swatch(l), l.ColorIsExpression);

            var name = Ellipsis(l.Id, id, _list.Width - 52 * _s - 90 * _s);
            canvas.DrawText(name, 52 * _s, y + 15.5f * _s, l.Visible ? id : hidden);
            var t = l.Type;
            canvas.DrawText(t, _list.Right - type.MeasureText(t) - 10 * _s, y + 15 * _s, type);
        }
        canvas.Restore();
        using var edge = new SKPaint { Color = Line, StrokeWidth = _s };
        canvas.DrawLine(_list.Right, TopBar * _s, _list.Right, _list.Bottom, edge);
    }

    // the colour a layer shows: its own, or the picker's while it is dragged
    // a colour the style does not set is MapLibre's default, black (style specification: fill-color, line-color,
    // text-color, circle-color, background-color all default to #000000); one set by zoom or data has none
    StyleColor? Swatch(StyleLayerInfo l)
        => _pickerFor == l.Id && _drag is Drag.SatVal or Drag.Hue or Drag.Alpha ? PickerColor()
            : l.Color ?? (l.ColorIsExpression || !l.HasColor ? null : StyleColor.Black);

    void DrawSwatch(SKCanvas canvas, SKRect r, StyleColor? colour, bool expression)
    {
        using var checker = new SKPaint { Color = new SKColor(0x55, 0x55, 0x55) };
        using var light = new SKPaint { Color = new SKColor(0x99, 0x99, 0x99) };
        canvas.DrawRect(r, checker);
        var half = r.Width / 2;
        canvas.DrawRect(new SKRect(r.Left, r.Top, r.Left + half, r.MidY), light);
        canvas.DrawRect(new SKRect(r.Left + half, r.MidY, r.Right, r.Bottom), light);
        if (colour is { } c)
        {
            using var fill = new SKPaint { Color = ToSk(c) };
            canvas.DrawRect(r, fill);
        }
        else if (expression)
        {
            // set by zoom or data: striped, as no single colour
            using var stripe = new SKPaint { Color = new SKColor(0xd0, 0xa0, 0x40), StrokeWidth = 2 * _s };
            canvas.Save(); canvas.ClipRect(r);
            for (float x = r.Left - r.Height; x < r.Right; x += 5 * _s) canvas.DrawLine(x, r.Bottom, x + r.Height, r.Top, stripe);
            canvas.Restore();
        }
        using var frame = new SKPaint { Color = new SKColor(0, 0, 0, 120), Style = SKPaintStyle.Stroke, StrokeWidth = _s };
        canvas.DrawRect(r, frame);
    }

    void DrawDetail(SKCanvas canvas)
    {
        _satVal = _hueBar = _alphaBar = _widthBar = _opacityBar = SKRect.Empty;
        var l = SelectedLayer;
        var x = ListWidth + 20 * _s;
        var y = TopBar * _s + 32 * _s;
        if (l is null)
        {
            using var dim = TextPaint(Dim, 12);
            canvas.DrawText("No layer selected.", x, y, dim);
            return;
        }
        var width = _size.X - x - 20 * _s;
        using var title = TextPaint(Text, 15, bold: true);
        using var sub = TextPaint(Dim, 11.5f);
        using var label = TextPaint(Text, 12);
        canvas.DrawText(Ellipsis(l.Id, title, width), x, y, title);
        y += 20 * _s;
        canvas.DrawText(l.Type + (l.SourceLayer is { } sl ? "  ·  source layer " + sl : ""), x, y, sub);

        // Visible
        y += 30 * _s;
        var check = new SKRect(x, y - 11 * _s, x + 14 * _s, y + 3 * _s);
        using var box = new SKPaint { Color = l.Visible ? Accent : Dim, Style = l.Visible ? SKPaintStyle.Fill : SKPaintStyle.Stroke, StrokeWidth = _s, IsAntialias = true };
        canvas.DrawRoundRect(check, 3 * _s, 3 * _s, box);
        if (l.Visible)
        {
            using var tick = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f * _s, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            using var p = new SKPath();
            p.MoveTo(check.Left + 3 * _s, check.MidY); p.LineTo(check.Left + 6 * _s, check.Bottom - 3.5f * _s); p.LineTo(check.Right - 3 * _s, check.Top + 3.5f * _s);
            canvas.DrawPath(p, tick);
        }
        canvas.DrawText("Visible", x + 22 * _s, y, label);
        var visibleRow = new SKRect(x, y - 14 * _s, x + 90 * _s, y + 6 * _s);
        var id = l.Id;
        var visible = l.Visible;
        _buttons.Add((visibleRow, () => Apply(new(id, StyleEditKind.Visible, StyleEdits.Visibility(!visible))),
            visible ? "hide this layer" : "show this layer"));

        // Colour
        if (l.HasColor)
        {
            y += 34 * _s;
            canvas.DrawText("Colour", x, y, label);
            if (l.ColorIsExpression && _pickerFor != l.Id)
                canvas.DrawText("set by zoom or data in the style: a pick replaces that", x + 60 * _s, y, sub);
            y += 12 * _s;
            if (_pickerFor != l.Id) LoadPicker(l);
            var side = Math.Min(200 * _s, width - 60 * _s);
            _satVal = new SKRect(x, y, x + side, y + side * 0.62f);
            _hueBar = new SKRect(_satVal.Right + 10 * _s, y, _satVal.Right + 26 * _s, _satVal.Bottom);
            _alphaBar = new SKRect(_hueBar.Right + 8 * _s, y, _hueBar.Right + 24 * _s, _satVal.Bottom);
            DrawPicker(canvas);
            y = _satVal.Bottom + 22 * _s;
            var c = PickerColor();
            DrawSwatch(canvas, new SKRect(x, y - 13 * _s, x + 30 * _s, y + 3 * _s), c, false);
            canvas.DrawText(Hex(c), x + 40 * _s, y, label);
        }

        // Width
        if (l.HasWidth)
        {
            y += 36 * _s;
            // unset: the specification's default, 1 px
            var shown = _drag == Drag.Width && _pickerFor == l.Id ? _dragWidth : l.Width ?? (l.WidthIsExpression ? null : 1.0);
            _widthBar = Slider(canvas, x, y, width, "Width", shown, 0, 20,
                shown is { } w ? $"{w:0.0} px" : "by zoom: a value replaces that");
        }

        // Opacity
        if (l.HasOpacity)
        {
            y += 36 * _s;
            var shown = _drag == Drag.Opacity && _pickerFor == l.Id ? _dragOpacity : l.Opacity ?? (l.OpacityIsExpression ? null : 1.0);
            _opacityBar = Slider(canvas, x, y, width, "Opacity", shown, 0, 1,
                shown is { } o ? $"{o:0.00}" : "by zoom: a value replaces that");
        }
    }

    SKRect Slider(SKCanvas canvas, float x, float y, float width, string name, double? value, double min, double max, string text)
    {
        using var label = TextPaint(Text, 12);
        using var valuePaint = TextPaint(Dim, 11.5f);
        canvas.DrawText(name, x, y, label);
        var bar = new SKRect(x + 70 * _s, y - 6 * _s, x + Math.Min(width - 70 * _s, 240 * _s), y - 2 * _s);
        using var track = new SKPaint { Color = Line, IsAntialias = true };
        canvas.DrawRoundRect(bar, 2 * _s, 2 * _s, track);
        if (value is { } v)
        {
            var t = (float)Math.Clamp((v - min) / (max - min), 0, 1);
            var cx = bar.Left + t * bar.Width;
            using var filled = new SKPaint { Color = Accent, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(bar.Left, bar.Top, cx, bar.Bottom), 2 * _s, 2 * _s, filled);
            using var knob = new SKPaint { Color = Text, IsAntialias = true };
            canvas.DrawCircle(cx, bar.MidY, 6 * _s, knob);
        }
        canvas.DrawText(text, bar.Right + 12 * _s, y, valuePaint);
        // the hit area is taller than the bar
        return new SKRect(bar.Left - 6 * _s, bar.Top - 9 * _s, bar.Right + 6 * _s, bar.Bottom + 9 * _s);
    }

    void DrawPicker(SKCanvas canvas)
    {
        var hueColour = HsvToSk(_hue, 1, 1, 1);
        using (var sat = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(_satVal.Left, 0), new SKPoint(_satVal.Right, 0), new[] { SKColors.White, hueColour }, SKShaderTileMode.Clamp) })
            canvas.DrawRect(_satVal, sat);
        using (var val = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, _satVal.Top), new SKPoint(0, _satVal.Bottom), new[] { SKColors.Transparent, SKColors.Black }, SKShaderTileMode.Clamp) })
            canvas.DrawRect(_satVal, val);
        var hues = Enumerable.Range(0, 7).Select(i => HsvToSk(i / 6.0, 1, 1, 1)).ToArray();
        using (var hue = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, _hueBar.Top), new SKPoint(0, _hueBar.Bottom), hues, SKShaderTileMode.Clamp) })
            canvas.DrawRect(_hueBar, hue);
        DrawSwatch(canvas, _alphaBar, null, false);
        var opaque = HsvToSk(_hue, _sat, _val, 1);
        using (var alpha = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, _alphaBar.Top), new SKPoint(0, _alphaBar.Bottom), new[] { opaque, opaque.WithAlpha(0) }, SKShaderTileMode.Clamp) })
            canvas.DrawRect(_alphaBar, alpha);

        using var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 2 * _s, IsAntialias = true };
        using var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 160), Style = SKPaintStyle.Stroke, StrokeWidth = 3.5f * _s, IsAntialias = true };
        var p = new SKPoint(_satVal.Left + (float)_sat * _satVal.Width, _satVal.Top + (float)(1 - _val) * _satVal.Height);
        canvas.DrawCircle(p, 6 * _s, shadow); canvas.DrawCircle(p, 6 * _s, ring);
        void Mark(SKRect bar, double t)
        {
            var yy = bar.Top + (float)t * bar.Height;
            var m = new SKRect(bar.Left - 2 * _s, yy - 2.5f * _s, bar.Right + 2 * _s, yy + 2.5f * _s);
            canvas.DrawRect(m, shadow); canvas.DrawRect(m, ring);
        }
        Mark(_hueBar, _hue);
        Mark(_alphaBar, 1 - _alpha);
    }

    void DrawStatus(SKCanvas canvas, string text)
    {
        using var back = new SKPaint { Color = new SKColor(0x00, 0x7a, 0xcc) };
        var top = _size.Y - StatusHeight * _s;
        canvas.DrawRect(0, top, _size.X, StatusHeight * _s, back);
        using var paint = TextPaint(SKColors.White, 12);
        canvas.DrawText(Ellipsis(text, paint, _size.X - 20 * _s), 10 * _s, top + 16.5f * _s, paint);
    }

    static string Ellipsis(string text, SKPaint paint, float width)
    {
        if (width <= 0) return "";
        if (paint.MeasureText(text) <= width) return text;
        var n = text.Length;
        while (n > 0 && paint.MeasureText(text[..n] + "…") > width) n--;
        return text[..n] + "…";
    }

    // ---- colour ------------------------------------------------------------------------------

    void LoadPicker(StyleLayerInfo l)
    {
        _pickerFor = l.Id;
        var c = l.Color ?? StyleColor.Black;
        (_hue, _sat, _val) = ToHsv(c.R, c.G, c.B);
        _alpha = c.A;
    }

    StyleColor PickerColor()
    {
        var (r, g, b) = FromHsv(_hue, _sat, _val);
        return new StyleColor(r, g, b, _alpha);
    }

    static SKColor ToSk(StyleColor c) => new((byte)Math.Round(Math.Clamp(c.R, 0, 1) * 255), (byte)Math.Round(Math.Clamp(c.G, 0, 1) * 255),
        (byte)Math.Round(Math.Clamp(c.B, 0, 1) * 255), (byte)Math.Round(Math.Clamp(c.A, 0, 1) * 255));

    static SKColor HsvToSk(double h, double s, double v, double a)
    {
        var (r, g, b) = FromHsv(h, s, v);
        return ToSk(new StyleColor(r, g, b, a));
    }

    static string Hex(StyleColor c)
    {
        var k = ToSk(c);
        return c.A < 0.999 ? $"#{k.Red:x2}{k.Green:x2}{k.Blue:x2}  alpha {c.A:0.00}" : $"#{k.Red:x2}{k.Green:x2}{k.Blue:x2}";
    }

    internal static (double H, double S, double V) ToHsv(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 1e-9)
            h = max == r ? ((g - b) / d % 6 + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, max <= 0 ? 0 : d / max, max);
    }

    internal static (double R, double G, double B) FromHsv(double h, double s, double v)
    {
        h = (h % 1 + 1) % 1 * 6;
        var i = (int)Math.Floor(h);
        var f = h - i;
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return (i % 6) switch
        {
            0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q),
        };
    }

    // ---- input ------------------------------------------------------------------------------

    public bool Notify(INotification notification, CallerInfo caller)
    {
        _s = Math.Max(1f, caller.Scaling);
        if (notification is MouseNotification mouse)
        {
            var client = mouse.ClientArea;
            var viewport = caller.ViewportBounds;
            _mouse = client.X > 0 && client.Y > 0
                ? new Vector2(mouse.Position.X * viewport.Width / client.X, mouse.Position.Y * viewport.Height / client.Y)
                : mouse.Position;
            return OnMouse(mouse);
        }
        if (notification is KeyDownNotification key) return OnKey(key);
        if (notification is KeyPressNotification press && !char.IsControl(press.KeyChar) && _session is { Problem: null })
        {
            _filter += press.KeyChar;
            _scroll = 0;
            return true;
        }
        return false;
    }

    bool OnMouse(MouseNotification mouse)
    {
        switch (mouse)
        {
            case MouseWheelNotification wheel when _list.Contains(_mouse.X, _mouse.Y):
                _scroll -= wheel.WheelDelta / 120f * 3 * RowHeight * _s;
                return true;

            case MouseDownNotification down when (down.Buttons & MouseButtons.Left) != 0:
                _note = null;
                foreach (var b in _buttons)
                    if (b.Rect.Contains(_mouse.X, _mouse.Y)) { b.Press(); return true; }
                if (_satVal.Contains(_mouse.X, _mouse.Y)) { _drag = Drag.SatVal; DragTo(); return true; }
                if (_hueBar.Contains(_mouse.X, _mouse.Y)) { _drag = Drag.Hue; DragTo(); return true; }
                if (_alphaBar.Contains(_mouse.X, _mouse.Y)) { _drag = Drag.Alpha; DragTo(); return true; }
                if (_widthBar.Contains(_mouse.X, _mouse.Y)) { _drag = Drag.Width; DragTo(); return true; }
                if (_opacityBar.Contains(_mouse.X, _mouse.Y)) { _drag = Drag.Opacity; DragTo(); return true; }
                if (_list.Contains(_mouse.X, _mouse.Y)) { ClickList(); return true; }
                return false;

            case MouseMoveNotification:
                if (_drag != Drag.None) DragTo();
                return true;

            case MouseUpNotification up when (up.Buttons & MouseButtons.Left) != 0 && _drag != Drag.None:
                DragTo();
                Commit();
                return true;

            case MouseLostNotification:
                if (_drag != Drag.None) Commit();
                return true;
        }
        return false;
    }

    void ClickList()
    {
        var rows = Visible;
        var i = (int)((_mouse.Y - _list.Top + _scroll) / (RowHeight * _s));
        if (i < 0 || i >= rows.Count) return;
        var l = rows[i];
        // the box at the row's start shows or hides; anywhere else selects
        if (_mouse.X < 26 * _s) Apply(new(l.Id, StyleEditKind.Visible, StyleEdits.Visibility(!l.Visible)));
        else { _selectedId = l.Id; _pickerFor = null; }
    }

    void DragTo()
    {
        static double T(float v, float a, float b) => Math.Clamp((v - a) / Math.Max(1e-3, b - a), 0, 1);
        switch (_drag)
        {
            case Drag.SatVal:
                _sat = T(_mouse.X, _satVal.Left, _satVal.Right);
                _val = 1 - T(_mouse.Y, _satVal.Top, _satVal.Bottom);
                break;
            case Drag.Hue: _hue = Math.Min(T(_mouse.Y, _hueBar.Top, _hueBar.Bottom), 0.9999); break;
            case Drag.Alpha: _alpha = 1 - T(_mouse.Y, _alphaBar.Top, _alphaBar.Bottom); break;
            case Drag.Width: _dragWidth = Math.Round(T(_mouse.X, _widthBar.Left + 6 * _s, _widthBar.Right - 6 * _s) * 20 * 2) / 2; _pickerFor = _selectedId; break;
            case Drag.Opacity: _dragOpacity = Math.Round(T(_mouse.X, _opacityBar.Left + 6 * _s, _opacityBar.Right - 6 * _s) * 100) / 100; _pickerFor = _selectedId; break;
        }
    }

    void Commit()
    {
        var drag = _drag;
        _drag = Drag.None;
        if (_selectedId is not { } id) return;
        switch (drag)
        {
            case Drag.SatVal or Drag.Hue or Drag.Alpha:
                var c = PickerColor();
                Apply(new(id, StyleEditKind.Color, StyleEdits.Color(new Color4((float)c.R, (float)c.G, (float)c.B, (float)c.A))));
                _pickerFor = id;   // keep the picker's hue, which a grey colour would lose on reading back
                break;
            case Drag.Width:
                Apply(new(id, StyleEditKind.Width, StyleEdits.Number((float)_dragWidth)));
                _pickerFor = null;
                break;
            case Drag.Opacity:
                Apply(new(id, StyleEditKind.Opacity, StyleEdits.Number((float)_dragOpacity)));
                _pickerFor = null;
                break;
        }
    }

    bool OnKey(KeyDownNotification key)
    {
        _note = null;
        if (key.CtrlKey)
        {
            if (key.KeyCode == Keys.Z && !key.ShiftKey) { Undo(); return true; }
            if (key.KeyCode == Keys.Y || key.KeyCode == Keys.Z && key.ShiftKey) { Redo(); return true; }
            return false;
        }
        var rows = Visible;
        switch (key.KeyCode)
        {
            case Keys.Back when _filter.Length > 0: _filter = _filter[..^1]; _scroll = 0; return true;
            case Keys.Escape when _filter.Length > 0: _filter = ""; _scroll = 0; return true;
            case Keys.Down or Keys.Up when rows.Count > 0:
                var at = rows.ToList().FindIndex(l => l.Id == _selectedId);
                at = Math.Clamp(at < 0 ? 0 : at + (key.KeyCode == Keys.Down ? 1 : -1), 0, rows.Count - 1);
                _selectedId = rows[at].Id;
                _pickerFor = null;
                var row = RowHeight * _s;
                if (at * row < _scroll) _scroll = at * row;
                if ((at + 1) * row > _scroll + _list.Height) _scroll = (at + 1) * row - _list.Height;
                return true;
        }
        return false;
    }
}
