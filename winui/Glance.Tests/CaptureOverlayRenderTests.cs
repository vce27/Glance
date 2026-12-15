using System.Drawing;
using System.Drawing.Imaging;
using Glance.Capture;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// ② Integration + ③ Regression: paint the real overlay and assert empty inpaint
/// does not leave solid white bars when compare is off and text exists.
/// </summary>
public class CaptureOverlayRenderTests
{
    [Fact]
    public void Integration_compare_off_with_text_skips_empty_inpaint_white_bars()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(32, 32, 36));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 320, 200),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            overlay.SetSelectionForTests(new Rectangle(40, 40, 240, 100));

            using var inpaint = LayoutImageFixtures.EmptyInpaint(240, 100);
            var pairs = new List<TranslationPair>
            {
                new() { Source = "hello", Target = "三个可疑模组都禁用了？", Bounds = new TranslationBounds { X = 10, Y = 10, Width = 200, Height = 20 } },
                new() { Source = "world", Target = "请检查 AutoFish", Bounds = new TranslationBounds { X = 10, Y = 50, Width = 200, Height = 20 } },
            };
            overlay.ShowTranslatedResult(LayoutImageFixtures.ToPngBytes(inpaint), pairs);

            using var painted = overlay.RenderToBitmapForTests();
            var sel = new Rectangle(40, 40, 240, 100);
            var pureWhite = CountPureWhite(painted, sel);
            var samples = SampleCount(sel);
            // Plain text on veil must not leave Youdao-style solid white replacement bars.
            Assert.True(
                pureWhite * 100 < samples * 12,
                $"expected few solid-white pixels after plain-text fallback, got {pureWhite}/{samples}");
        });
    }

    [Fact]
    public void Integration_compare_off_without_text_skips_empty_inpaint_stretch()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(32, 32, 36));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 320, 200),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            overlay.SetSelectionForTests(new Rectangle(40, 40, 240, 100));

            using var inpaint = LayoutImageFixtures.EmptyInpaint(240, 100);
            // No pairs → no text; empty inpaint must not be stretched into the selection.
            overlay.ShowTranslatedResult(LayoutImageFixtures.ToPngBytes(inpaint), pairs: null);

            using var painted = overlay.RenderToBitmapForTests();
            var sel = new Rectangle(40, 40, 240, 100);
            var pureWhite = CountPureWhite(painted, sel);
            var samples = SampleCount(sel);
            Assert.True(
                pureWhite * 100 < samples * 12,
                $"empty inpaint without text still stretched white bars: {pureWhite}/{samples}");
        });
    }

    [Fact]
    public void Integration_empty_pairs_and_null_image_do_not_throw()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(120, 80, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.Black);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 120, 80),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.SetSelectionForTests(new Rectangle(10, 10, 80, 40));
            overlay.ShowTranslatedResult(null, []);
            overlay.ShowTranslatedResult([], null);
            using var painted = overlay.RenderToBitmapForTests();
            Assert.Equal(120, painted.Width);
        });
    }

    [Fact]
    public void Repeat_show_translated_result_twice_stays_stable()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(200, 120, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(20, 20, 24));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 200, 120),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            overlay.SetSelectionForTests(new Rectangle(20, 20, 160, 70));

            using var inpaint = LayoutImageFixtures.EmptyInpaint(160, 70);
            var bytes = LayoutImageFixtures.ToPngBytes(inpaint);
            var pairs = new List<TranslationPair>
            {
                new() { Target = "第一行译文" },
                new() { Target = "第二行译文" },
            };

            overlay.ShowTranslatedResult(bytes, pairs);
            using var first = overlay.RenderToBitmapForTests();
            overlay.ShowTranslatedResult(bytes, pairs);
            using var second = overlay.RenderToBitmapForTests();

            var sel = new Rectangle(20, 20, 160, 70);
            Assert.Equal(CountPureWhite(first, sel), CountPureWhite(second, sel));
        });
    }

    [Fact]
    public void Regression_source_compare_off_prefers_plain_text()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("CaptureOverlayForm.cs"),
            "void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection)");
        Assert.Contains("fillSelection", body, StringComparison.Ordinal);
        Assert.Contains("DrawPlainTranslation", body, StringComparison.Ordinal);
        Assert.Contains("!fillSelection", body, StringComparison.Ordinal);
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Integration_thin_selection_compare_card_grows_for_full_text()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 480, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(28, 28, 32));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 480),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            // 字幕级矮选区：旧逻辑会把卡片高度钳在 ~1.4×选区，译文被省略。
            overlay.SetSelectionForTests(new Rectangle(80, 80, 280, 28));
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "Create anything with Claude",
                    Target = "用 Claude 创造一切。从构思初稿到打磨成品，随时把想法变成现实。",
                },
            ]);

            Assert.True(
                overlay.TranslationCardHeightForTests > 56,
                $"card should expand beyond thin selection, got {overlay.TranslationCardHeightForTests}");
            Assert.True(
                overlay.TranslationCardWidthForTests >= 280,
                $"card width should be at least selection width, got {overlay.TranslationCardWidthForTests}");

            // 对比开：卡片区域应出现浅色底板像素（非纯暗屏）。
            using var painted = overlay.RenderToBitmapForTests();
            var cardTop = 80 + 28 + 10;
            var light = 0;
            for (var y = cardTop; y < Math.Min(cardTop + overlay.TranslationCardHeightForTests, 470); y += 3)
            for (var x = 80; x < 80 + Math.Min(overlay.TranslationCardWidthForTests, 400); x += 3)
            {
                var c = painted.GetPixel(x, y);
                if (c.R > 200 && c.G > 200 && c.B > 200) light++;
            }
            Assert.True(light > 40, $"expected light compare-card pixels, got {light}");
        });
    }

    [Fact]
    public void Boundary_very_long_translation_card_caps_by_screen_not_selection()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.Black);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 800, 600),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            overlay.SetSelectionForTests(new Rectangle(40, 40, 200, 24));
            var longZh = string.Concat(Enumerable.Repeat("这是一段很长的截图译文用于验证卡片高度按屏幕比例封顶而不是被矮选区裁掉。", 8));
            overlay.ShowTranslatedResult(null, [new TranslationPair { Source = "x", Target = longZh }]);

            Assert.True(overlay.TranslationCardHeightForTests > 100);
            Assert.True(
                overlay.TranslationCardHeightForTests <= 600 * 0.48 + 1,
                $"card exceeded screen cap: {overlay.TranslationCardHeightForTests}");
        });
    }

    [Fact]
    public void Empty_target_text_keeps_minimal_card_height()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(200, 160, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.DimGray);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 200, 160),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            overlay.SetSelectionForTests(new Rectangle(20, 20, 120, 40));
            overlay.ShowTranslatedResult(null, [new TranslationPair { Source = "hi", Target = "   " }]);
            Assert.True(overlay.TranslationCardHeightForTests <= 56);
        });
    }

    [Fact]
    public void Repeat_thin_selection_card_height_is_stable()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(24, 24, 28));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 400),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            overlay.SetSelectionForTests(new Rectangle(60, 60, 260, 26));
            var pairs = new List<TranslationPair>
            {
                new()
                {
                    Source = "Create anything with Claude",
                    Target = "用 Claude 创造一切，把想法变成现实。",
                },
            };

            overlay.ShowTranslatedResult(null, pairs);
            var h1 = overlay.TranslationCardHeightForTests;
            var w1 = overlay.TranslationCardWidthForTests;
            overlay.ShowTranslatedResult(null, pairs);
            Assert.Equal(h1, overlay.TranslationCardHeightForTests);
            Assert.Equal(w1, overlay.TranslationCardWidthForTests);
        });
    }

    private static int CountPureWhite(Bitmap bmp, Rectangle sel)
    {
        var n = 0;
        for (var y = sel.Top; y < sel.Bottom; y += 2)
        for (var x = sel.Left; x < sel.Right; x += 2)
        {
            var c = bmp.GetPixel(x, y);
            if (c.R >= 250 && c.G >= 250 && c.B >= 250 && c.A >= 250)
                n++;
        }
        return n;
    }

    private static int SampleCount(Rectangle sel)
        => ((sel.Height + 1) / 2) * ((sel.Width + 1) / 2);

    private static void RunSta(Action action) => TestSource.RunSta(action);
}
