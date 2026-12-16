using System.Drawing;
using System.Drawing.Imaging;
using Glance.Capture;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class NativeTextReplaceTests
{
    [Fact]
    public void Contrasting_dark_bg_is_white()
        => Assert.Equal(Color.White, NativeTextReplace.Contrasting(Color.FromArgb(20, 40, 80)));

    [Fact]
    public void Contrasting_light_bg_is_dark()
    {
        var c = NativeTextReplace.Contrasting(Color.FromArgb(245, 245, 248));
        Assert.True(NativeTextReplace.Luma(c) < 0.4f);
    }

    [Fact]
    public void ResolveRegions_uses_bounds_when_present()
    {
        var sel = new Rectangle(100, 200, 120, 24);
        var regions = NativeTextReplace.ResolveRegions(
            sel,
            [new TranslationPair
            {
                Source = "FanControl",
                Target = "风扇控制",
                Bounds = new TranslationBounds { X = 4, Y = 2, Width = 100, Height = 18 },
            }],
            "忽略");

        Assert.Single(regions);
        Assert.Equal("风扇控制", regions[0].Text);
        Assert.Equal(new Rectangle(104, 202, 100, 18), regions[0].Box);
    }

    [Fact]
    public void ResolveRegions_falls_back_to_selection_when_no_bounds()
    {
        var sel = new Rectangle(50, 60, 140, 28);
        var regions = NativeTextReplace.ResolveRegions(
            sel,
            [new TranslationPair { Source = "FanControl", Target = "风扇控制" }],
            "风扇控制");

        Assert.Single(regions);
        Assert.Equal("风扇控制", regions[0].Text);
        Assert.True(sel.Contains(regions[0].Box));
    }

    [Fact]
    public void ResolveRegions_empty_without_text()
        => Assert.Empty(NativeTextReplace.ResolveRegions(
            new Rectangle(0, 0, 40, 20), [], ""));

    [Fact]
    public void SampleBackground_avoids_bright_ink_on_dark_wallpaper()
    {
        using var bmp = new Bitmap(200, 80, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(18, 48, 96)); // wallpaper
            using var ink = new SolidBrush(Color.White);
            g.FillRectangle(ink, new Rectangle(40, 20, 100, 20)); // fake glyph block
        }

        var sel = new Rectangle(0, 0, 200, 80);
        var box = new Rectangle(40, 20, 100, 20);
        var bg = NativeTextReplace.SampleBackground(bmp, sel, box);
        Assert.True(NativeTextReplace.Luma(bg) < 0.35f, $"bg should stay dark, got {bg}");
    }

    [Fact]
    public void Integration_paint_replaces_dark_label_without_white_veil()
    {
        TestSource.RunSta(() =>
        {
            using var screen = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
            {
                g.Clear(Color.FromArgb(16, 42, 88));
                using var ink = new SolidBrush(Color.White);
                using var font = new Font("Segoe UI", 12f, FontStyle.Regular);
                g.DrawString("FanControl", font, ink, new PointF(48, 78));
            }

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 320, 200),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            overlay.SetSelectionForTests(new Rectangle(40, 72, 140, 28));
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "FanControl",
                    Target = "风扇控制",
                    Bounds = new TranslationBounds { X = 8, Y = 4, Width = 120, Height = 18 },
                },
            ]);

            using var painted = overlay.RenderToBitmapForTests();
            var sel = new Rectangle(40, 72, 140, 28);
            var pureWhite = 0;
            var bright = 0;
            var samples = 0;
            for (var y = sel.Top; y < sel.Bottom; y += 2)
            for (var x = sel.Left; x < sel.Right; x += 2)
            {
                var c = painted.GetPixel(x, y);
                samples++;
                // Old veil was ~252 gray-white; native erase should keep dark wallpaper.
                if (c.R >= 245 && c.G >= 245 && c.B >= 245) pureWhite++;
                if (c.R > 200 && c.G > 200 && c.B > 200) bright++;
            }

            Assert.True(pureWhite * 100 < samples * 15,
                $"native path must not wash selection white: {pureWhite}/{samples}");
            Assert.True(bright > 4, $"expected white glyph pixels for 风扇控制, got {bright}");
        });
    }
}
