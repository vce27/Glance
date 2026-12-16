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

    /// <summary>有框用框；无框时用整段选区（图标名/字幕一行）。</summary>
    public static List<Region> ResolveRegions(
        Rectangle selection,
        IReadOnlyList<Glance.Core.TranslationPair> pairs,
        string fallbackText)
    {
        var list = new List<Region>();

        foreach (var p in pairs)
        {
            if (p.Bounds is null || string.IsNullOrWhiteSpace(p.Target)) continue;
            var b = p.Bounds;
            // Bounds are crop-local pixels (same space as the selection content).
            var rx = selection.X + (int)Math.Round(b.X);
            var ry = selection.Y + (int)Math.Round(b.Y);
            var rw = Math.Max(8, (int)Math.Round(b.Width));
            var rh = Math.Max(10, (int)Math.Round(b.Height));
            var box = Rectangle.Intersect(selection, new Rectangle(rx, ry, rw, rh));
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

        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var joined = string.IsNullOrWhiteSpace(fallbackText)
            ? string.Join("", regions.Select(r => r.Text))
            : fallbackText.Trim();

        // 长文/多框：整块换行绘制。按 OCR 小框塞字号会细到看不见。
        if (ShouldPaintAsSingleBlock(regions, joined))
        {
            PaintSingleBlock(g, screen, selection, joined, fontFamily);
            return true;
        }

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
            if (erase.Width <= 0 || erase.Height <= 0) erase = box;

            using (var brush = new SolidBrush(bg))
                g.FillRectangle(brush, erase);

            DrawFitted(g, region.Text, box, fg, fontFamily);
        }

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
        FontFamily fontFamily)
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

        var px = FitWrappedFontSize(g, text, fontFamily, textRect);
        using var font = new Font(fontFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
        TextRenderer.DrawText(
            g,
            text,
            font,
            textRect,
            fg,
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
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

    public static float FitFontSize(Graphics g, string text, FontFamily family, Rectangle box)
    {
        if (string.IsNullOrEmpty(text) || box.Width < 4 || box.Height < 4)
            return 12f;

        var maxByHeight = Math.Max(12f, box.Height * 0.88f);
        var hi = Math.Min(42f, maxByHeight);
        var lo = 11f;
        var best = lo;
        var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoClip,
        };

        for (var i = 0; i < 10; i++)
        {
            var mid = (lo + hi) / 2f;
            using var font = new Font(family, mid, FontStyle.Regular, GraphicsUnit.Pixel);
            var size = g.MeasureString(text, font, new SizeF(box.Width * 1.05f, box.Height * 1.2f), format);
            if (size.Width <= box.Width * 1.02f && size.Height <= box.Height * 1.05f)
            {
                best = mid;
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Clamp(best, 11f, maxByHeight);
    }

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

    private static void DrawFitted(
        Graphics g, string text, Rectangle box, Color fg, FontFamily family)
    {
        var px = FitFontSize(g, text, family, box);
        using var font = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
        TextRenderer.DrawText(
            g,
            text,
            font,
            box,
            fg,
            TextFormatFlags.VerticalCenter
                | TextFormatFlags.HorizontalCenter
                | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPadding
                | TextFormatFlags.NoPrefix);
    }
}
