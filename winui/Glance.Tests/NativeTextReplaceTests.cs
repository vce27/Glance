using System.Drawing;
using System.Drawing.Imaging;
using Glance.Capture;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class NativeTextReplaceTests
{
    [Fact]
    public void TextArea_stops_at_neighbor_column_and_next_line_in_same_column()
    {
        var selection = new Rectangle(0, 0, 400, 160);
        NativeTextReplace.Region[] regions =
        [
            new(new Rectangle(10, 10, 100, 20), "左"),
            new(new Rectangle(210, 10, 100, 20), "右"),
            new(new Rectangle(10, 50, 100, 20), "下一行"),
            new(new Rectangle(210, 35, 100, 20), "右下一行"),
        ];
        Assert.Equal(Rectangle.FromLTRB(10, 10, 210, 50),
            NativeTextReplace.TextArea(regions[0].Box, selection, regions));
        Assert.Equal(Rectangle.FromLTRB(210, 10, 400, 35),
            NativeTextReplace.TextArea(regions[1].Box, selection, regions));
    }

    [Fact]
    public void Multiple_ocr_lines_keep_their_vertical_positions()
    {
        TestSource.RunSta(() =>
        {
            using var screen = new Bitmap(500, 140);
            using (var bg = Graphics.FromImage(screen)) bg.Clear(Color.Black);
            using var result = (Bitmap)screen.Clone();
            using var g = Graphics.FromImage(result);
            using var family = new FontFamily("Microsoft YaHei UI");
            var selection = new Rectangle(10, 10, 480, 120);
            TranslationPair[] pairs =
            [
                new() { Target = "第一行翻译", Bounds = new() { X = 8, Y = 10, Width = 300, Height = 22 } },
                new() { Target = "第二行翻译并保持原来的位置", Bounds = new() { X = 8, Y = 70, Width = 400, Height = 22 } },
            ];
            Assert.True(NativeTextReplace.TryPaint(g, screen, selection, pairs, "", family));
            int BrightPixels(int top, int bottom)
            {
                var count = 0;
                for (var y = top; y < bottom; y++)
                for (var x = 18; x < 300; x++)
                    if (NativeTextReplace.Luma(result.GetPixel(x, y)) > 0.7f) count++;
                return count;
            }
            Assert.True(BrightPixels(20, 42) > 20);
            Assert.True(BrightPixels(80, 102) > 20);
            Assert.Equal(0, BrightPixels(48, 72));
        });
    }

    [Fact]
    public void Result_font_uses_median_line_height_and_ignores_tiny_boxes()
    {
        var pairs = new[]
        {
            new Glance.Core.TranslationPair { Bounds = new() { Height = 4 } },
            new Glance.Core.TranslationPair { Bounds = new() { Height = 20 } },
            new Glance.Core.TranslationPair { Bounds = new() { Height = 22 } },
            new Glance.Core.TranslationPair { Bounds = new() { Height = 24 } },
        };
        Assert.Equal(20.9f, NativeTextReplace.ResultFontPixels(pairs), 2);
        Assert.Equal(16f, NativeTextReplace.ResultFontPixels([]));
    }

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
    public void ResolveRegions_keeps_all_text_when_some_bounds_are_missing()
    {
        var selection = new Rectangle(10, 20, 300, 100);
        var regions = NativeTextReplace.ResolveRegions(selection,
        [
            new() { Target = "第一行", Bounds = new() { X = 5, Y = 5, Width = 80, Height = 20 } },
            new() { Target = "第二行" },
        ], "");
        var region = Assert.Single(regions);
        Assert.Equal(selection, region.Box);
        Assert.Equal("第一行\n第二行", region.Text);
    }

    [Fact]
    public void ResolveRegions_clips_fractional_bounds_to_selection()
    {
        var regions = NativeTextReplace.ResolveRegions(new Rectangle(100, 200, 80, 30),
            [new() { Target = "译文", Bounds = new() { X = -2.5, Y = 2.5, Width = 100, Height = 40 } }], "");
        Assert.Equal(Rectangle.FromLTRB(100, 202, 180, 230), Assert.Single(regions).Box);
    }

    [Fact]
    public void Overlay_uses_physical_pixel_bounds_on_a_monitor_with_negative_coordinates()
    {
        TestSource.RunSta(() =>
        {
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(-800, -100, 800, 600),
                Bitmap = new Bitmap(800, 600),
            });
            Assert.Equal(new Rectangle(-800, -100, 800, 600), overlay.Bounds);
            Assert.Equal(System.Windows.Forms.AutoScaleMode.None, overlay.AutoScaleMode);
        });
    }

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
    public void ResolveRegions_skips_icon_pairs_where_target_equals_source()
    {
        var sel = new Rectangle(0, 0, 200, 100);
        var regions = NativeTextReplace.ResolveRegions(sel,
        [
            new TranslationPair
            {
                Source = "L", Target = "L",
                Bounds = new TranslationBounds { X = 10, Y = 10, Width = 12, Height = 12 },
            },
            new TranslationPair
            {
                Source = "Hermes couldn't start", Target = "赫尔墨斯无法启动",
                Bounds = new TranslationBounds { X = 30, Y = 10, Width = 120, Height = 18 },
            },
        ], "");

        var r = Assert.Single(regions);
        Assert.Equal("赫尔墨斯无法启动", r.Text);
        Assert.Equal(new Rectangle(30, 10, 120, 18), r.Box);

        Assert.Empty(NativeTextReplace.ResolveRegions(sel,
        [
            new TranslationPair
            {
                Source = "L", Target = "L",
                Bounds = new TranslationBounds { X = 10, Y = 10, Width = 12, Height = 12 },
            },
        ], "L"));
    }

    [Fact]
    public void Long_translation_wraps_inside_box_instead_of_clipping_one_line()
    {
        TestSource.RunSta(() =>
        {
            using var screen = new Bitmap(300, 160);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.White);
            using var result = (Bitmap)screen.Clone();
            using var g2 = Graphics.FromImage(result);
            using var family = new FontFamily("Microsoft YaHei UI");
            var selection = new Rectangle(0, 0, 300, 160);
            var box = new Rectangle(20, 20, 200, 44);
            TranslationPair[] pairs =
            [
                new()
                {
                    Source = "Hermes' background service didn't come up.",
                    Target = "赫尔墨斯的后台服务未启动。请尝试以下恢复步骤。",
                    Bounds = new TranslationBounds { X = 20, Y = 20, Width = 200, Height = 44 },
                },
                new() { Source = "Retry", Target = "重试", Bounds = new TranslationBounds { X = 20, Y = 120, Width = 36, Height = 15 } },
                new() { Source = "Open logs", Target = "打开日志", Bounds = new TranslationBounds { X = 80, Y = 120, Width = 67, Height = 15 } },
                new() { Source = "Title", Target = "赫尔墨斯无法启动", Bounds = new TranslationBounds { X = 20, Y = 90, Width = 160, Height = 17 } },
            ];
            Assert.True(NativeTextReplace.TryPaint(g2, screen, selection, pairs, "", family));

            int DarkInBand(int top, int bottom)
            {
                var n = 0;
                for (var y = top; y < bottom; y++)
                for (var x = box.Left; x < box.Right; x++)
                    if (NativeTextReplace.Luma(result.GetPixel(x, y)) < 0.4f) n++;
                return n;
            }
            Assert.True(DarkInBand(box.Top, box.Top + 20) > 20, "first wrapped line missing");
            // Old code chose SingleLine when the wrapped height fit the box, clipping everything into one row.
            Assert.True(DarkInBand(box.Top + 20, box.Top + 44) > 20, "long translation stayed on a single clipped line");
            var overflow = 0;
            for (var y = box.Top; y < box.Top + 44; y++)
            for (var x = box.Right + 4; x < result.Width; x++)
                if (NativeTextReplace.Luma(result.GetPixel(x, y)) < 0.4f) overflow++;
            Assert.Equal(0, overflow);
        });
    }

    [Fact]
    public void SampleBackground_keeps_colored_button_fill_inside_small_selection()
    {
        using var bmp = new Bitmap(300, 120, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            using var blue = new SolidBrush(Color.FromArgb(88, 166, 255));
            g.FillRectangle(blue, new Rectangle(20, 30, 90, 34));
            using var white = new SolidBrush(Color.White);
            g.FillRectangle(white, new Rectangle(46, 42, 34, 12)); // fake label glyphs on the button
        }

        var selection = new Rectangle(10, 20, 220, 80);
        var box = new Rectangle(46, 42, 34, 12);
        var bg = NativeTextReplace.SampleBackground(bmp, selection, box);
        Assert.True(bg.B > bg.R + 80 && bg.G > bg.R + 40, $"expected the button fill, got {bg}");
    }

    [Fact]
    public void EnsureContrast_keeps_light_ink_on_blue_button()
    {
        var bg = Color.FromArgb(88, 166, 255);
        var fg = Color.FromArgb(245, 250, 255);
        var outC = NativeTextReplace.EnsureContrast(fg, bg);
        Assert.True(NativeTextReplace.Luma(outC) > 0.8f, $"white button label must stay light, got {outC}");
    }

    [Fact]
    public void Contrasting_medium_blue_button_uses_white_ink()
        => Assert.Equal(Color.White, NativeTextReplace.Contrasting(Color.FromArgb(88, 166, 255)));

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
                $"long Chinese replace must leave readable dark ink, got {darkInk}/{samples}");
            Assert.True(lightBg * 100 >= samples * 40,
                $"white card must stay light, got {lightBg}/{samples}");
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
