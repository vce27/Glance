using System.Drawing;
using Glance.Core;

namespace Glance.Capture;

/// <summary>
/// Youdao's OCR-translated layout JPEG redraws everything it thinks is text — including UI icons
/// it misreads as letters (e.g. a warning triangle becomes "L", a refresh glyph becomes "t").
/// Everything outside OCR text boxes (icons, checkboxes, glyph buttons) is kept pixel-perfect by
/// Youdao, so we restore those small non-text ink islands from the original screenshot on top of
/// the layout image. This keeps the translated layout identical to the original while bringing
/// back the symbols Youdao's own renderer drops.
/// </summary>
public static class LayoutIconRestore
{
    private const int InkThreshold = 42;
    private const int WindowRadius = 4;
    private const int MaxIconSide = 40;
    private const int MaxIconArea = 1600;
    private const int MinIconArea = 5;

    /// <summary>Short letter/symbol OCR blob (icon misread as text), e.g. "L" → "L".</summary>
    public static bool IsIconLikePair(TranslationPair pair)
    {
        var src = (pair.Source ?? "").Trim();
        var tgt = (pair.Target ?? "").Trim();
        if (src.Length == 0 || src.Length > 2 || tgt.Length > 2) return false;
        foreach (var ch in src)
            if (ch > 0x7F) return false; // CJK/emoji blobs aren't ASCII icon misreads
        if (src == tgt) return true;
        foreach (var ch in tgt)
            if (ch > 0x7F) return false;
        return true;
    }

    /// <summary>
    /// Finds small original-image ink blobs inside <paramref name="selection"/> that sit outside
    /// translated text boxes. Returned rectangles are in full screenshot coordinates.
    /// </summary>
    public static List<Rectangle> Compute(Bitmap screen, Rectangle selection, IReadOnlyList<TranslationPair> pairs)
    {
        var result = new List<Rectangle>();
        if (screen.Width <= 0 || screen.Height <= 0) return result;
        var sel = Rectangle.Intersect(selection, new Rectangle(0, 0, screen.Width, screen.Height));
        if (sel.Width < 8 || sel.Height < 8) return result;

        var textRects = new List<Rectangle>();
        foreach (var p in pairs)
        {
            if (p.Bounds is not { } b || IsIconLikePair(p)) continue;
            var r = new Rectangle(
                selection.X + (int)Math.Floor(b.X),
                selection.Y + (int)Math.Floor(b.Y),
                Math.Max(1, (int)Math.Ceiling(b.Width)),
                Math.Max(1, (int)Math.Ceiling(b.Height)));
            r.Inflate(1, 1);
            r = Rectangle.Intersect(r, sel);
            if (!r.IsEmpty) textRects.Add(r);
        }

        var w = sel.Width;
        var h = sel.Height;
        var luma = new byte[w * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var c = screen.GetPixel(sel.X + x, sel.Y + y);
            luma[y * w + x] = (byte)((c.R * 30 + c.G * 59 + c.B * 11) / 100);
        }

        // Separable local max so dark strokes on colored panels (e.g. refresh icon on a blue
        // button) are detected without treating the whole panel fill as ink.
        var localMax = LocalMax(luma, w, h, WindowRadius);
        var ink = new bool[w * h];
        for (var i = 0; i < ink.Length; i++)
            ink[i] = luma[i] + InkThreshold < localMax[i];

        var visited = new bool[w * h];
        var stack = new Stack<int>();
        for (var start = 0; start < ink.Length; start++)
        {
            if (!ink[start] || visited[start]) continue;
            visited[start] = true;
            stack.Push(start);
            int minX = w, minY = h, maxX = -1, maxY = -1, area = 0;
            var oversized = false;
            while (stack.Count > 0)
            {
                var idx = stack.Pop();
                var px = idx % w;
                var py = idx / w;
                area++;
                if (area > MaxIconArea) oversized = true;
                if (px < minX) minX = px;
                if (px > maxX) maxX = px;
                if (py < minY) minY = py;
                if (py > maxY) maxY = py;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    var nx = px + dx;
                    var ny = py + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    var ni = ny * w + nx;
                    if (!ink[ni] || visited[ni]) continue;
                    visited[ni] = true;
                    stack.Push(ni);
                }
            }
            if (oversized || area < MinIconArea) continue;
            var box = new Rectangle(sel.X + minX, sel.Y + minY, maxX - minX + 1, maxY - minY + 1);
            var longSide = Math.Max(box.Width, box.Height);
            var shortSide = Math.Min(box.Width, box.Height);
            // Icons are compact blobs; long thin strips are panel borders/dividers, not symbols.
            if (longSide > MaxIconSide || longSide > shortSide * 3 + 2) continue;
            if (textRects.Any(t => t.IntersectsWith(box))) continue;
            bool safeGrow = true;
            foreach (var t in textRects)
                if (t.IntersectsWith(Rectangle.Inflate(box, 1, 1))) { safeGrow = false; break; }
            if (safeGrow) box.Inflate(1, 1);
            box = Rectangle.Intersect(box, sel);
            if (box.IsEmpty) continue;
            Merge(result, box);
        }
        return result;
    }

    private static void Merge(List<Rectangle> list, Rectangle box)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].IntersectsWith(box) && !Rectangle.Inflate(list[i], 1, 1).IntersectsWith(box)) continue;
            list[i] = Rectangle.Union(list[i], box);
            return;
        }
        list.Add(box);
    }

    private static byte[] LocalMax(byte[] src, int w, int h, int radius)
    {
        var tmp = new byte[w * h];
        var dst = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            for (var x = 0; x < w; x++)
            {
                byte m = 0;
                var from = Math.Max(0, x - radius);
                var to = Math.Min(w - 1, x + radius);
                for (var k = from; k <= to; k++)
                    if (src[row + k] > m) m = src[row + k];
                tmp[row + x] = m;
            }
        }
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++)
            {
                byte m = 0;
                var from = Math.Max(0, y - radius);
                var to = Math.Min(h - 1, y + radius);
                for (var k = from; k <= to; k++)
                {
                    var v = tmp[k * w + x];
                    if (v > m) m = v;
                }
                dst[y * w + x] = m;
            }
        }
        return dst;
    }
}
