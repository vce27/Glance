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
    public void SampleBackground_white_card_ignores_dark_page_chrome()
    {
        // GitHub About-style: dark page, white description card — erase must stay white.
        using var bmp = new Bitmap(400, 200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(13, 17, 23));
            using var card = new SolidBrush(Color.White);
            g.FillRectangle(card, new Rectangle(40, 40, 320, 80));
            using var ink = new SolidBrush(Color.FromArgb(30, 30, 30));
            g.FillRectangle(ink, new Rectangle(60, 60, 16, 16)); // fake glyph
        }

        var sel = new Rectangle(40, 40, 320, 80);
        var box = new Rectangle(60, 60, 16, 16);
        var bg = NativeTextReplace.SampleBackground(bmp, sel, box);
        Assert.True(NativeTextReplace.Luma(bg) > 0.75f, $"bg should stay light on white card, got {bg}");
    }

    [Fact]
    public void SampleBackground_never_hardcodes_near_black_fallback()
    {
        using var bmp = new Bitmap(40, 20, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(Color.FromArgb(250, 250, 250));
        var bg = NativeTextReplace.SampleBackground(bmp, new Rectangle(0, 0, 40, 20), new Rectangle(0, 0, 40, 20));
        Assert.True(NativeTextReplace.Luma(bg) > 0.7f, $"empty-ring fallback must follow selection, got {bg}");
    }

    [Fact]
    public void ShouldPaintAsSingleBlock_for_long_chinese_copy()
    {
        var text = "一款轻量级的实时内存管理应用程序，可用于监控和清理您电脑上的系统内存。";
        Assert.True(NativeTextReplace.ShouldPaintAsSingleBlock(
            [new NativeTextReplace.Region(new Rectangle(0, 0, 40, 12), text)],
            text));
    }

    [Fact]
    public void EnsureContrast_boosts_washed_gray_on_white()
    {
        var fg = NativeTextReplace.EnsureContrast(Color.FromArgb(180, 180, 180), Color.White);
        Assert.True(NativeTextReplace.Luma(fg) < 0.35f, $"expected dark ink, got {fg}");
    }

    [Fact]
    public void Integration_long_chinese_on_white_card_stays_readable()
    {
        TestSource.RunSta(() =>
        {
            using var screen = new Bitmap(720, 320, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
            {
                g.Clear(Color.FromArgb(13, 17, 23));
                using var card = new SolidBrush(Color.White);
                g.FillRectangle(card, new Rectangle(48, 40, 624, 200));
            }

            // Same About-style paragraph the user couldn't read.
            const string zh =
                "一款轻量级的实时内存管理应用程序，可用于监控和清理您电脑上的系统内存。"
                + "该程序利用了未公开的内部系统功能（原生 API）来清除系统缓存（系统工作集、工作集、备用页面列表、已修改页面列表），"
                + "但清除效果因情况而异，大约在 10% 到 50% 之间。该程序与 Windows XP SP3、Windows 7 SP1 及更高版本的操作系统兼容。";
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 720, 320),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            overlay.SetSelectionForTests(new Rectangle(48, 40, 624, 200));
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "A lightweight real-time memory management application…",
                    Target = zh,
                    // Tiny OCR crumb — old path micro-fitted and became invisible.
                    Bounds = new TranslationBounds { X = 12, Y = 12, Width = 64, Height = 12 },
                },
            ]);

            using var painted = overlay.RenderToBitmapForTests();
            var outDir = @"D:\code\Glance\artifacts\selftest-replace";
            Directory.CreateDirectory(outDir);
            var png = Path.Combine(outDir, "about-long-zh.png");
            painted.Save(png, ImageFormat.Png);

            var darkInk = 0;
            var lightBg = 0;
            var samples = 0;
            for (var y = 56; y < 220; y += 2)
            for (var x = 64; x < 650; x += 2)
            {
                var c = painted.GetPixel(x, y);
                samples++;
                var l = NativeTextReplace.Luma(c);
                if (l < 0.35f) darkInk++;
                if (l > 0.85f) lightBg++;
            }

            Assert.True(samples > 0);
            Assert.True(darkInk * 100 >= samples * 4,
                $"long Chinese replace must leave readable dark ink, got {darkInk}/{samples} (see {png})");
            Assert.True(lightBg * 100 >= samples * 40,
                $"white card must stay light, got {lightBg}/{samples} (see {png})");
        });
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
