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

        foreach (var region in regions)
        {
            var box = region.Box;
            if (box.Width < 4 || box.Height < 4) continue;

            var bg = SampleBackground(screen, selection, box);
            var fg = SampleInkOrContrast(screen, box, bg);

            // 略放大抹除范围，盖住抗锯齿描边。
            var erase = Rectangle.Inflate(box, 1, 1);
            erase = Rectangle.Intersect(selection, erase);
            if (erase.Width <= 0 || erase.Height <= 0) erase = box;

            using (var brush = new SolidBrush(bg))
                g.FillRectangle(brush, erase);

            DrawFitted(g, region.Text, box, fg, fontFamily);
        }

        return true;
    }

    public static Color SampleBackground(Bitmap bmp, Rectangle selection, Rectangle textBox)
    {
        long r = 0, g = 0, b = 0;
        var n = 0;

        void Acc(int x, int y)
        {
            if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) return;
            // Prefer samples outside the glyph box (wallpaper / UI chrome).
            if (textBox.Contains(x, y)) return;
            if (!selection.Contains(x, y)) return;
            var c = bmp.GetPixel(x, y);
            r += c.R; g += c.G; b += c.B;
            n++;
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

        if (n == 0)
        {
            // Last resort: average a few pixels from the box edge itself.
            for (var x = textBox.Left; x < textBox.Right; x += 3)
            {
                if (x < 0 || x >= bmp.Width) continue;
                if (textBox.Top >= 0 && textBox.Top < bmp.Height)
                {
                    var c = bmp.GetPixel(x, textBox.Top);
                    r += c.R; g += c.G; b += c.B; n++;
                }
            }
        }

        if (n == 0) return Color.FromArgb(32, 32, 36);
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
            return 10f;

        var maxByHeight = Math.Max(9f, box.Height * 0.92f);
        var hi = Math.Min(42f, maxByHeight);
        var lo = 8f;
        var best = lo;
        var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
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

        return Math.Clamp(best, 8f, maxByHeight);
    }

    private static void DrawFitted(
        Graphics g, string text, Rectangle box, Color fg, FontFamily family)
    {
        var px = FitFontSize(g, text, family, box);
        using var font = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(fg);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoClip,
        };
        g.DrawString(text, font, brush, box, format);
    }
}
