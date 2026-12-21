using System;
using System.Collections.Generic;
using VL.Core;
using VL.Core.Import;
using VL.Skia;

namespace VL.Globe;

// The content of the "Style Editor" window that VL.Globe.HDE.vl opens (an editor extension: WindowFactory + SkiaWindow,
// the shape of VL.HDE's Template.HDE.vl). Hidden: only the HDE document uses it.
//
// Which StyleEditor it edits (2026-12-21): the one whose Open Editor was pressed last; else one selected in the patch
// (HDE.API CurrentSelection holds live elements whose Element has a UniqueId, read by name, as GeometryEditorWindow
// does - VL.Lang's ILiveElement is in an editor assembly this package does not reference); else the one shown; else
// the one made last.

/// <summary>The canvas of the Style Editor window. Used by the editor extension.</summary>
[ProcessNode(Name = "StyleEditorWindow", Category = "Globe.Styles")]
[Smell(SymbolSmell.Hidden)]
public sealed class StyleEditorWindowNode
{
    readonly StyleEditorLayer _layer = new();

    /// <summary>Shows the StyleEditor whose Open Editor was pressed, or the selected one, or the last one shown.</summary>
    /// <param name="selection">The editor's current selection.</param>
    /// <param name="title">A title for the window.</param>
    /// <returns>The layer to draw in the window.</returns>
    public ILayer Update(IEnumerable<object>? selection, out string title)
    {
        var target = StyleEditorNode.TakeRequested() ?? Selected(selection);
        if (target is null && _layer.Target is { IsAlive: true } shown) target = shown;
        target ??= StyleEditorNode.Latest;
        _layer.Target = target;
        title = _layer.Title;
        return _layer;
    }

    static StyleEditorNode? Selected(IEnumerable<object>? selection)
    {
        if (selection is null) return null;
        foreach (var item in selection)
        {
            if (item is null) continue;
            try
            {
                var element = item.GetType().GetProperty("Element")?.GetValue(item);
                if (element?.GetType().GetProperty("UniqueId")?.GetValue(element) is UniqueId id
                    && StyleEditorNode.Find(id) is { } node)
                    return node;
            }
            catch (Exception)
            {
                // a selection item of a shape we do not know: not a style node
            }
        }
        return null;
    }
}
