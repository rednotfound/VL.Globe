using System;
using System.Collections.Generic;
using SkiaSharp;

namespace VL.Globe.Engine.Symbols;

// Glyphs drawn from the machine's own fonts (LabelStyle, docs/DESIGN-DATAVIZ.md 3c, the user 2026-12-25: "选 B 用本地字体"):
// a layer's labels fetch nothing, and every script draws - CJK through the system's fallback (Microsoft YaHei on Windows).
// GL JS draws CJK this way by default (its localIdeographFontFamily, with Mapbox's TinySDF); here every glyph is.
//
// Each glyph as a glyph server sends it (Glyph): rendered at 24 px (ONE_EM) with Skia, a 3-px border, and turned into a
// signed-distance field by TinySDF's method (mapbox/tiny-sdf: radius 8, cutoff 0.25, Felzenszwalb's distance transform of
// the inside and the outside). Its top is the server fonts' measure, the glyph's height above the baseline less 26: Open
// Sans 'A' (18 px high) is -8 and 'x' -13 in MapLibre's fixtures, so local and fetched glyphs share the shaping.
internal static class LocalGlyphs
{
    const int Size = 24, Buffer = Glyph.Border, TopAdjust = 26;
    const double Radius = 8, Cutoff = 0.25;
    const double Inf = 1e20;

    static readonly object Lock = new();
    static readonly SKTypeface Base = SKTypeface.Default;
    static readonly Dictionary<int, SKTypeface> Fallbacks = new();

    /// <summary>The glyph of <paramref name="codePoint"/> from the system's sans-serif or the font that has it; null for a control character.</summary>
    public static Glyph? Draw(int codePoint)
    {
        if (codePoint < 0x20 || codePoint is >= 0x7f and < 0xa0) return null;
        lock (Lock)
        {
            var typeface = TypefaceFor(codePoint);
            using var font = new SKFont(typeface, Size) { Subpixel = true, Edging = SKFontEdging.Antialias };
            var text = char.ConvertFromUtf32(codePoint);
            var glyphs = new[] { font.GetGlyph(codePoint) };
            if (glyphs[0] == 0) return null;   // no font has it: drawn as nothing, as a server's missing glyph
            var widths = new float[1];
            var bounds = new SKRect[1];
            font.GetGlyphWidths(glyphs, widths, bounds);
            var b = bounds[0];
            int advance = (int)Math.Round(widths[0]);
            if (b.Width <= 0 || b.Height <= 0) return new Glyph(codePoint, Array.Empty<byte>(), 0, 0, 0, -TopAdjust, advance);
            int left = (int)Math.Floor(b.Left), ascent = (int)Math.Ceiling(-b.Top);
            int width = Math.Min(Size * 2, (int)Math.Ceiling(b.Right) - left);
            int height = Math.Min(Size * 2, ascent + (int)Math.Ceiling(b.Bottom));
            int w = width + 2 * Buffer, h = height + 2 * Buffer;
            var alpha = new byte[w * h];
            var info = new SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul);
            // drawn into a bitmap: the glyph's box at the border, its baseline at the ascent
            using (var bitmap = new SKBitmap(info))
            using (var canvas = new SKCanvas(bitmap))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawText(text, Buffer - left, Buffer + ascent, font, paint);
                canvas.Flush();
                var px = bitmap.Bytes;
                for (int y = 0; y < h; y++) Array.Copy(px, y * bitmap.RowBytes, alpha, y * w, w);
            }
            return new Glyph(codePoint, Sdf(alpha, w, h), width, height, left, ascent - TopAdjust, advance);
        }
    }

    static SKTypeface TypefaceFor(int codePoint)
    {
        if (Base.ContainsGlyph(codePoint)) return Base;
        if (Fallbacks.TryGetValue(codePoint, out var known)) return known;
        var found = SKFontManager.Default.MatchCharacter(Base.FamilyName, codePoint) ?? Base;
        Fallbacks[codePoint] = found;
        return found;
    }

    // TinySDF (mapbox/tiny-sdf index.js): the squared distance to the edge from outside and from inside, an antialiased
    // pixel counting as a fraction of a pixel from it; value 255 - 255 * (d / radius + cutoff)
    internal static byte[] Sdf(byte[] alpha, int w, int h)
    {
        int n = w * h;
        var outer = new double[n];
        var inner = new double[n];
        for (int i = 0; i < n; i++)
        {
            double a = alpha[i] / 255.0;
            outer[i] = a >= 1 ? 0 : a <= 0 ? Inf : Math.Pow(Math.Max(0, 0.5 - a), 2);
            inner[i] = a >= 1 ? Inf : a <= 0 ? 0 : Math.Pow(Math.Max(0, a - 0.5), 2);
        }
        int max = Math.Max(w, h);
        var f = new double[max]; var z = new double[max + 1]; var v = new int[max];
        Edt(outer, w, h, f, v, z);
        Edt(inner, w, h, f, v, z);
        var sdf = new byte[n];
        for (int i = 0; i < n; i++)
        {
            double d = Math.Sqrt(outer[i]) - Math.Sqrt(inner[i]);
            sdf[i] = (byte)Math.Clamp(Math.Round(255 - 255 * (d / Radius + Cutoff)), 0, 255);
        }
        return sdf;
    }

    // Felzenszwalb and Huttenlocher's 2D squared distance transform: columns, then rows
    static void Edt(double[] data, int w, int h, double[] f, int[] v, double[] z)
    {
        for (int x = 0; x < w; x++) Edt1d(data, x, w, h, f, v, z);
        for (int y = 0; y < h; y++) Edt1d(data, y * w, 1, w, f, v, z);
    }

    // tiny-sdf's edt1d, line for line
    static void Edt1d(double[] grid, int offset, int stride, int length, double[] f, int[] v, double[] z)
    {
        v[0] = 0; z[0] = -Inf; z[1] = Inf;
        f[0] = grid[offset];
        for (int q = 1, k = 0; q < length; q++)
        {
            f[q] = grid[offset + q * stride];
            double q2 = (double)q * q, s;
            do
            {
                int r = v[k];
                s = (f[q] - f[r] + q2 - (double)r * r) / (q - r) / 2;
            } while (s <= z[k] && --k > -1);
            k++; v[k] = q; z[k] = s; z[k + 1] = Inf;
        }
        for (int q = 0, k = 0; q < length; q++)
        {
            while (z[k + 1] < q) k++;
            int r = v[k];
            double qr = q - r;
            grid[offset + q * stride] = f[r] + qr * qr;
        }
    }
}
