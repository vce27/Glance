using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Glance.Capture;

/// <summary>
/// 有道式「原地换字」：按 OCR 框取底色抹掉原文，再按框适配字号重绘译文。
/// </summary>
internal static class NativeTextReplace
{
    public readonly record struct Region(Rectangle Box, string Text);

    private static bool ValidBounds(Glance.Core.TranslationBounds? b) => b is not null
        && double.IsFinite(b.X) && double.IsFinite(b.Y)
        && double.IsFinite(b.Width) && double.IsFinite(b.Height) && b.Width > 0 && b.Height > 0;

    /// <summary>有框用框；无框时用整段选区（图标名/字幕一行）。</summary>
    public static List<Region> ResolveRegions(
        Rectangle selection,
        IReadOnlyList<Glance.Core.TranslationPair> pairs,
        string fallbackText)
    {
        var list = new List<Region>();
        var targets = pairs.Where(p => !string.IsNullOrWhiteSpace(p.Target)).ToList();
        // A partial set of boxes cannot position the remaining text reliably.
        if (targets.Count > 0 && targets.Any(p => !ValidBounds(p.Bounds)))
            return selection.IsEmpty ? list : [new Region(selection, string.Join("\n", targets.Select(p => p.Target.Trim())))];

        foreach (var p in targets)
        {
            var b = p.Bounds!;
            // Bounds are crop-local pixels (same space as the selection content).
            var left = (int)Math.Clamp(Math.Floor(b.X), 0, selection.Width);
            var top = (int)Math.Clamp(Math.Floor(b.Y), 0, selection.Height);
            var right = (int)Math.Clamp(Math.Ceiling(b.X + b.Width), 0, selection.Width);
            var bottom = (int)Math.Clamp(Math.Ceiling(b.Y + b.Height), 0, selection.Height);
            var box = Rectangle.FromLTRB(selection.X + left, selection.Y + top,
                selection.X + right, selection.Y + bottom);
            if (box.Width > 0 && box.Height > 0)
                list.Add(new Region(box, p.Target.Trim()));
        }

        if (list.Count > 0) return list;

        if (string.IsNullOrWhiteSpace(fallbackText) || selection.IsEmpty)
            return list;

        var padX = Math.Clamp(selection.Width / 30, 1, 4);
        var padY = Math.Clamp(selection.Height / 8, 0, 3);
        var full = Rectangle.Inflate(selection, -padX, -padY);
        if (full.Width < 8 || full.Height < 8) full = selection;
        list.Add(new Region(full, fallbackText.Trim()));
        return list;
    }

    public static bool TryPaint(
        Graphics g,
        Bitmap screen,
        Rectangle selection,
        IReadOnlyList<Glance.Core.TranslationPair> pairs,
        string fallbackText,
        FontFamily fontFamily)
    {
        var regions = ResolveRegions(selection, pairs, fallbackText);
        if (regions.Count == 0) return false;
        var fontPixels = ResultFontPixels(pairs);

        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var joined = string.IsNullOrWhiteSpace(fallbackText)
            ? string.Join("", regions.Select(r => r.Text))
            : fallbackText.Trim();

        // Preserve real OCR positions. Only use the whole selection for missing or tiny bounds.
        var partialBounds = pairs.Count(p => !string.IsNullOrWhiteSpace(p.Target)) > 1
            && pairs.Any(p => !string.IsNullOrWhiteSpace(p.Target) && !ValidBounds(p.Bounds));
        var usableBounds = pairs.Any(p => p.Bounds is { Height: >= 15, Width: > 0 });
        if (partialBounds || (!usableBounds && ShouldPaintAsSingleBlock(regions, joined)))
        {
            PaintSingleBlock(g, screen, selection, partialBounds ? regions[0].Text : joined, fontFamily, fontPixels);
            return true;
        }

        var inks = new List<(Region Region, Color Ink)>();
        foreach (var region in regions)
        {
            var box = region.Box;
            if (box.Width < 4 || box.Height < 4) continue;

            var bg = SampleBackground(screen, selection, box);
            var fg = EnsureContrast(SampleInkOrContrast(screen, box, bg), bg);

            // 放大抹除：中文抗锯齿描边比 +1 宽，抹不干净会留下「墨块」。
            var pad = Math.Clamp(Math.Max(box.Height / 6, 2), 2, 8);
            var erase = Rectangle.Inflate(box, pad, Math.Max(2, pad / 2));
            erase = Rectangle.Intersect(selection, erase);
            var area = TextArea(box, selection, regions);
            erase = Rectangle.FromLTRB(erase.Left, erase.Top, Math.Min(erase.Right, area.Right),
                Math.Min(erase.Bottom, area.Bottom));
            if (erase.Width <= 0 || erase.Height <= 0) erase = box;

            using (var brush = new SolidBrush(bg))
                g.FillRectangle(brush, erase);

            inks.Add((region, fg));
        }

        // Erase all source boxes before drawing any translation, so adjacent boxes cannot erase new text.
        foreach (var (region, ink) in inks)
            DrawFitted(g, region.Text, region.Box, selection, regions, ink, fontFamily, fontPixels);

        return true;
    }

    /// <summary>Long / multi-box copy must not be micro-fitted into OCR crumbs.</summary>
    public static bool ShouldPaintAsSingleBlock(IReadOnlyList<Region> regions, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.Length >= 36) return true;
        if (Glance.Core.TextScript.CountCjk(t) >= 20) return true;
        if (regions.Count >= 2 && t.Length >= 18) return true;
        if (regions.Count > 0)
        {
            var avgH = regions.Average(r => r.Box.Height);
            if (avgH < 16 && t.Length > 12) return true;
        }
        return false;
    }

    public static void PaintSingleBlock(
        Graphics g,
        Bitmap screen,
        Rectangle selection,
        string text,
        FontFamily fontFamily,
        float fontPixels)
    {
        var probe = Rectangle.Inflate(selection, -Math.Max(8, selection.Width / 8), -Math.Max(4, selection.Height / 6));
        if (probe.Width < 8 || probe.Height < 8) probe = selection;
        var bg = SampleBackground(screen, selection, probe);
        var fg = Contrasting(bg);

        var erase = Rectangle.Intersect(selection, Rectangle.Inflate(selection, -1, -1));
        if (erase.Width > 0 && erase.Height > 0)
        {
            using var brush = new SolidBrush(bg);
            g.FillRectangle(brush, erase);
        }

        var pad = Math.Clamp(Math.Min(selection.Width, selection.Height) / 20, 4, 10);
        var textRect = Rectangle.Inflate(selection, -pad, -pad);
        if (textRect.Width < 8 || textRect.Height < 8) textRect = selection;

        var px = Math.Min(fontPixels, FitWrappedFontSize(g, text, fontFamily, textRect));
        using var font = new Font(fontFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
        TextRenderer.DrawText(
            g,
            text,
            font,
            textRect,
            fg,
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
    }

    // Use one size for all OCR regions in a selection.
    public static float ResultFontPixels(IReadOnlyList<Glance.Core.TranslationPair> pairs)
    {
        var heights = pairs.Where(p => p.Bounds is { Height: >= 15 })
            .Select(p => p.Bounds!.Height).OrderBy(h => h).ToArray();
        return heights.Length == 0 ? 16f : (float)Math.Clamp(heights[heights.Length / 2] * 0.95, 12, 24);
    }

    public static Color EnsureContrast(Color fg, Color bg)
    {
        if (Math.Abs(Luma(fg) - Luma(bg)) >= 0.40f)
            return fg;
        return Contrasting(bg);
    }

    public static Color SampleBackground(Bitmap bmp, Rectangle selection, Rectangle textBox)
    {
        var samples = new List<Color>(64);

        void Acc(int x, int y)
        {
            if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) return;
            // Prefer samples outside the glyph box (wallpaper / UI chrome).
            if (textBox.Contains(x, y)) return;
            if (!selection.Contains(x, y)) return;
            samples.Add(bmp.GetPixel(x, y));
        }

        // Ring just outside the text box.
        var ring = Rectangle.Inflate(textBox, 4, 4);
        ring = Rectangle.Intersect(selection, ring);
        for (var x = ring.Left; x < ring.Right; x += 2)
        {
            Acc(x, ring.Top);
            Acc(x, ring.Bottom - 1);
        }
        for (var y = ring.Top; y < ring.Bottom; y += 2)
        {
            Acc(ring.Left, y);
            Acc(ring.Right - 1, y);
        }

        // Corners of the selection as wallpaper fallback.
        Acc(selection.Left + 2, selection.Top + 2);
        Acc(selection.Right - 3, selection.Top + 2);
        Acc(selection.Left + 2, selection.Bottom - 3);
        Acc(selection.Right - 3, selection.Bottom - 3);

        // Sparse fill of selection (still outside glyph box) — stabilizes white cards on dark pages.
        var stepX = Math.Max(2, selection.Width / 10);
        var stepY = Math.Max(2, selection.Height / 6);
        for (var y = selection.Top + 1; y < selection.Bottom; y += stepY)
        for (var x = selection.Left + 1; x < selection.Right; x += stepX)
            Acc(x, y);

        if (samples.Count == 0)
        {
            // Last resort: average a few pixels from the box edge itself.
            for (var x = textBox.Left; x < textBox.Right; x += 3)
            {
                if (x < 0 || x >= bmp.Width) continue;
                if (textBox.Top >= 0 && textBox.Top < bmp.Height)
                    samples.Add(bmp.GetPixel(x, textBox.Top));
            }
        }

        if (samples.Count == 0)
            return EstimateSelectionWallpaper(bmp, selection);

        return RobustAverage(samples, EstimateSelectionWallpaper(bmp, selection));
    }

    /// <summary>
    /// Drop luma outliers (e.g. dark page chrome next to a white card) so erase never
    /// paints a black blotch on light UI.
    /// </summary>
    public static Color RobustAverage(IReadOnlyList<Color> samples, Color fallback)
    {
        if (samples.Count == 0) return fallback;

        var lumas = new float[samples.Count];
        for (var i = 0; i < samples.Count; i++)
            lumas[i] = Luma(samples[i]);
        Array.Sort(lumas);
        var median = lumas[lumas.Length / 2];

        long r = 0, g = 0, b = 0;
        var n = 0;
        for (var i = 0; i < samples.Count; i++)
        {
            var c = samples[i];
            if (Math.Abs(Luma(c) - median) > 0.28f) continue;
            r += c.R; g += c.G; b += c.B;
            n++;
        }

        if (n == 0) return fallback;
        return Color.FromArgb((int)(r / n), (int)(g / n), (int)(b / n));
    }

    /// <summary>Selection-wide wallpaper guess — never a hard-coded near-black.</summary>
    public static Color EstimateSelectionWallpaper(Bitmap bmp, Rectangle selection)
    {
        if (selection.Width < 2 || selection.Height < 2)
            return Color.FromArgb(245, 245, 245);

        long r = 0, g = 0, b = 0;
        var n = 0;
        var stepX = Math.Max(1, selection.Width / 12);
        var stepY = Math.Max(1, selection.Height / 8);
        for (var y = selection.Top; y < selection.Bottom; y += stepY)
        for (var x = selection.Left; x < selection.Right; x += stepX)
        {
            if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) continue;
            var c = bmp.GetPixel(x, y);
            r += c.R; g += c.G; b += c.B;
            n++;
        }

        if (n == 0) return Color.FromArgb(245, 245, 245);
        return Color.FromArgb((int)(r / n), (int)(g / n), (int)(b / n));
    }

    public static Color SampleInkOrContrast(Bitmap bmp, Rectangle textBox, Color bg)
    {
        var bgL = Luma(bg);
        long r = 0, g = 0, b = 0;
        var n = 0;
        var step = Math.Max(1, Math.Min(textBox.Width, textBox.Height) / 12);

        for (var y = textBox.Top; y < textBox.Bottom; y += step)
        for (var x = textBox.Left; x < textBox.Right; x += step)
        {
            if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) continue;
            var c = bmp.GetPixel(x, y);
            if (Math.Abs(Luma(c) - bgL) < 0.22f) continue;
            r += c.R; g += c.G; b += c.B;
            n++;
        }

        if (n >= 3)
            return Color.FromArgb((int)(r / n), (int)(g / n), (int)(b / n));

        return Contrasting(bg);
    }

    public static Color Contrasting(Color bg)
        => Luma(bg) < 0.55f ? Color.White : Color.FromArgb(28, 28, 30);

    public static float Luma(Color c)
        => (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255f;

    public static float FitWrappedFontSize(Graphics g, string text, FontFamily family, Rectangle box)
    {
        if (string.IsNullOrEmpty(text) || box.Width < 8 || box.Height < 8)
            return 13f;

        const TextFormatFlags flags =
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
        var lo = 12f;
        var hi = Math.Min(22f, Math.Max(13f, box.Height * 0.22f));
        var best = lo;
        for (var i = 0; i < 10; i++)
        {
            var mid = (lo + hi) / 2f;
            using var font = new Font(family, mid, FontStyle.Regular, GraphicsUnit.Pixel);
            var size = TextRenderer.MeasureText(g, text, font, new Size(box.Width, int.MaxValue), flags);
            if (size.Height <= box.Height && size.Width <= box.Width + 4)
            {
                best = mid;
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Clamp(best, 12f, 22f);
    }

    internal static Rectangle TextArea(Rectangle box, Rectangle selection, IReadOnlyList<Region> regions)
    {
        var right = selection.Right;
        foreach (var region in regions)
        {
            var other = region.Box;
            if (other.Left > box.Left && other.Top < box.Bottom && other.Bottom > box.Top)
                right = Math.Min(right, other.Left);
        }
        right = Math.Max(box.Left + 1, right);
        var bottom = regions.Where(r => r.Box.Top > box.Top && r.Box.Left < right && r.Box.Right > box.Left)
            .Select(r => r.Box.Top).DefaultIfEmpty(selection.Bottom).Min();
        return Rectangle.FromLTRB(box.Left, box.Top, right, Math.Max(box.Bottom, bottom));
    }

    private static void DrawFitted(
        Graphics g, string text, Rectangle box, Rectangle selection, IReadOnlyList<Region> regions,
        Color fg, FontFamily family, float fontPixels)
    {
        using var font = new Font(family, fontPixels, FontStyle.Regular, GraphicsUnit.Pixel);
        // Keep the OCR left edge and baseline. Allow a longer translation to use the space to its right.
        var textBox = TextArea(box, selection, regions);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        var size = TextRenderer.MeasureText(g, text, font, new Size(textBox.Width, int.MaxValue),
            flags | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        if (size.Height > textBox.Height && fontPixels > 10)
        {
            var lo = 10f;
            var hi = fontPixels;
            for (var i = 0; i < 8; i++)
            {
                var mid = (lo + hi) / 2;
                using var candidate = new Font(family, mid, FontStyle.Regular, GraphicsUnit.Pixel);
                var measured = TextRenderer.MeasureText(g, text, candidate, new Size(textBox.Width, int.MaxValue),
                    flags | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
                if (measured.Height <= textBox.Height) lo = mid;
                else hi = mid;
            }
            var smaller = lo;
            using var fitted = new Font(family, smaller, FontStyle.Regular, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, text, fitted, textBox, fg,
                flags | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis);
            return;
        }
        var drawBox = size.Height <= box.Height
            ? new Rectangle(box.Left, box.Top, textBox.Width, box.Height)
            : textBox;
        TextRenderer.DrawText(
            g,
            text,
            font,
            drawBox,
            fg,
            flags | (size.Height <= box.Height
                ? TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                : TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl));
    }
}
