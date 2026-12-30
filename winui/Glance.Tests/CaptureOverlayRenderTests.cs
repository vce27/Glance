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
    public void Compare_dark_selection_keeps_dark_card_and_line_spacing()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 400);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(12, 15, 20));
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 400), Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            overlay.SetSelectionForTests(new Rectangle(40, 200, 540, 100));
            overlay.ShowTranslatedResult(null,
            [
                new() { Target = "第一行译文", Bounds = new() { X = 8, Y = 10, Width = 200, Height = 22 } },
                new() { Target = "第二行译文", Bounds = new() { X = 8, Y = 65, Width = 300, Height = 22 } },
            ]);
            Assert.Equal(100, overlay.TranslationCardHeightForTests);
            var card = overlay.TranslationCardForTests;
            using var painted = overlay.RenderToBitmapForTests();
            Assert.True(NativeTextReplace.Luma(painted.GetPixel(card.Right - 20, card.Y + 40)) < 0.2f);
            int Bright(int top, int bottom)
            {
                var count = 0;
                for (var y = card.Y + top; y < card.Y + bottom; y++)
                for (var x = card.X + 8; x < card.X + 180; x++)
                    if (NativeTextReplace.Luma(painted.GetPixel(x, y)) > 0.7f) count++;
                return count;
            }
            Assert.True(Bright(10, 32) > 20);
            Assert.True(Bright(65, 87) > 20);
            Assert.Equal(0, Bright(36, 60));
        });
    }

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
            "void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection, Color? ink = null)");
        Assert.Contains("DrawPlainTranslation", body, StringComparison.Ordinal);
        Assert.DoesNotContain("TryDrawRegionTexts", body, StringComparison.Ordinal);
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Integration_thin_selection_compare_card_twins_youdao_short_line()
    {
        RunSta(() =>
        {
            // 有道感：短句对比气泡 ≈ 选区同高，白底，贴在上方。
            using var screen = new Bitmap(640, 480, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
            {
                g.Clear(Color.FromArgb(246, 248, 250));
                using var ink = new SolidBrush(Color.FromArgb(87, 96, 106));
                using var font = new Font("Segoe UI", 11f, FontStyle.Regular);
                g.DrawString("github-actions released this", font, ink, 84, 84);
            }

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 480),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            const int selY = 80;
            const int selH = 28;
            overlay.SetSelectionForTests(new Rectangle(80, selY, 280, selH));
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "github-actions released this",
                    Target = "github-actions 发布了这个",
                },
            ]);

            Assert.True(
                Math.Abs(overlay.TranslationCardHeightForTests - selH) <= 4,
                $"short Youdao twin should match selection height, got {overlay.TranslationCardHeightForTests}");
            // 矮行短句可略宽于选区以保单行；多行段落才锁死同宽。
            Assert.True(
                overlay.TranslationCardWidthForTests is >= 280 and <= 420,
                $"short tip width out of range: {overlay.TranslationCardWidthForTests}");

            using var painted = overlay.RenderToBitmapForTests();
            var cardH = overlay.TranslationCardHeightForTests;
            var cardTop = selY - cardH - 6; // LayoutTranslationCard prefers above
            var pureWhite = 0;
            var light = 0;
            var samples = 0;
            for (var y = cardTop; y < Math.Min(cardTop + cardH, selY - 1); y += 2)
            for (var x = 80; x < 80 + overlay.TranslationCardWidthForTests; x += 2)
            {
                var c = painted.GetPixel(x, y);
                samples++;
                if (c.R >= 250 && c.G >= 250 && c.B >= 250) pureWhite++;
                if (c.R >= 180 && c.G >= 180 && c.B >= 180) light++;
            }
            Assert.True(samples > 0);
            // 毛玻璃：浅色底，不是整块纯白。
            Assert.True(light > samples / 4, $"expected frosted light tip, got light={light}/{samples}");
            Assert.True(pureWhite < samples * 0.9, $"frosted tip should not be solid white, got {pureWhite}/{samples}");
        });
    }

    [Fact]
    public void Regression_compare_frost_must_not_blit_source_glyphs_under_card()
    {
        // 气泡矩形常压在原文上；若把该矩形缩放送上，对比气泡会浮出模糊中文。
        var body = TestSource.MethodBody(
            TestSource.Fixture("CaptureOverlayForm.cs"),
            "void DrawFrostedGlassCard");
        Assert.Contains("CompareBackground", body, StringComparison.Ordinal);
        Assert.DoesNotContain("src.Width / 10", body, StringComparison.Ordinal);
        Assert.DoesNotContain("HighQualityBicubic", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Integration_compare_on_keeps_original_in_selection_not_target()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
            {
                g.Clear(Color.FromArgb(246, 248, 250));
                using var ink = new SolidBrush(Color.FromArgb(20, 20, 20));
                using var font = new Font("Segoe UI", 14f, FontStyle.Regular);
                // Unique dark ink block in the selection — must survive compare-on paint.
                g.FillRectangle(ink, 80, 100, 40, 20);
            }

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 400),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            overlay.SetSelectionForTests(new Rectangle(80, 96, 280, 28));
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "OCR software",
                    Target = "OCR software, free and offline.",
                },
            ]);

            using var painted = overlay.RenderToBitmapForTests();
            var c = painted.GetPixel(90, 110);
            Assert.True(
                c.R < 40 && c.G < 40 && c.B < 40,
                $"compare-on selection must keep original pixels, got {c}");
        });
    }

    [Fact]
    public void Integration_thin_selection_compare_card_grows_for_full_text()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 480, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.FromArgb(246, 248, 250));

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 480),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            // 长译文仍要撑开，不能被矮选区裁成省略号。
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
                overlay.TranslationCardHeightForTests > 40,
                $"card should expand beyond thin selection, got {overlay.TranslationCardHeightForTests}");
            Assert.Equal(280, overlay.TranslationCardWidthForTests);
        });
    }

    [Fact]
    public void Integration_compare_paragraph_matches_selection_width_like_youdao()
    {
        RunSta(() =>
        {
            // 有道：气泡与选区同宽 → 换行行数接近原文，而不是加宽后压成更少行。
            using var screen = new Bitmap(900, 600, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
                g.Clear(Color.White);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 900, 600),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            var sel = new Rectangle(40, 200, 420, 160);
            overlay.SetSelectionForTests(sel);
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "Show the battery level of wireless mice, headsets, keyboards and controllers on the Windows 10/11 taskbar. Lightweight tray app, no vendor software needed. Supports Logitech, Razer, SteelSeries, Corsair, HyperX, Glorious, PS4/PS5 DualSense, Xbox and Bluetooth devices.",
                    Target = "在 Windows 10/11 任务栏上显示无线鼠标、耳机、键盘和控制器的电池电量。轻量级托盘应用，无需厂商软件。支持 Logitech、Razer、SteelSeries、Corsair、HyperX、Glorious、PS4/PS5 DualSense、Xbox 及蓝牙设备。",
                },
            ]);

            Assert.Equal(sel.Width, overlay.TranslationCardWidthForTests);
            Assert.True(
                overlay.TranslationCardHeightForTests >= (int)(sel.Height * 0.55),
                $"card height should stay near selection block, got {overlay.TranslationCardHeightForTests} vs sel {sel.Height}");
        });
    }

    [Fact]
    public void Integration_craft_anything_line_keeps_full_text_and_toolbar_clear()
    {
        RunSta(() =>
        {
            // 复现用户截图：宽扁选区 + 长句对比；气泡不得裁句，工具条不得压原文。
            using var screen = new Bitmap(900, 500, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen))
            {
                g.Clear(Color.FromArgb(255, 255, 255));
                using var ink = new SolidBrush(Color.FromArgb(31, 35, 40));
                using var font = new Font("Segoe UI", 14f, FontStyle.Regular);
                g.DrawString(
                    "Craft anything: understand how any software works, and craft your own.",
                    font, ink, 40, 120);
            }

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 900, 500),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            var sel = new Rectangle(40, 118, 700, 26);
            overlay.SetSelectionForTests(sel);
            const string zh = "打造一切：理解任何软件的工作原理，并打造你自己的。";
            overlay.ShowTranslatedResult(null,
            [
                new TranslationPair
                {
                    Source = "Craft anything: understand how any software works, and craft your own.",
                    Target = zh,
                },
            ]);

            Assert.True(
                overlay.TranslationCardHeightForTests > sel.Height + 8,
                $"long craft-anything line must grow card, got {overlay.TranslationCardHeightForTests}");

            var card = overlay.TranslationCardForTests;
            Assert.True(card.Bottom <= sel.Y - 2 || card.Y >= sel.Bottom + 2,
                $"card should not cover selection, card={card} sel={sel}");

            var (compare, copy) = overlay.ToolbarForTests();
            var bar = Rectangle.Union(compare, copy);
            Assert.False(bar.IntersectsWith(sel), $"toolbar covers selection: bar={bar} sel={sel}");
            Assert.False(bar.IntersectsWith(card), $"toolbar covers card: bar={bar} card={card}");

            // 源码层：对比绘制不得再 EndEllipsis 裁句。
            var body = TestSource.MethodBody(
                TestSource.Fixture("CaptureOverlayForm.cs"),
                "void DrawPlainTranslation(Graphics g, Rectangle dest, bool thin, Color? ink = null)");
            Assert.Contains("!compare &&", body, StringComparison.Ordinal);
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

    [Fact]
    public void Toolbar_copy_translation_returns_copied_text_in_result()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(24, 24, 28));
            var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 320, 200),
                Bitmap = (Bitmap)screen.Clone(),
            });
            try
            {
                overlay.SetSelectionForTests(new Rectangle(20, 20, 200, 60));
                overlay.ShowTranslatedResult(null,
                [
                    new TranslationPair { Source = "hello", Target = "你好" },
                    new TranslationPair { Source = "world", Target = "世界" },
                ]);
                string? written = null;
                overlay.ClipboardWriterForTests = text => { written = text; return true; };

                overlay.CopyTranslationForTests();

                // Regression: the host used to see ClipboardText == null and report「未识别到文字」.
                Assert.Equal("你好\n世界", written);
                Assert.NotNull(overlay.Result);
                Assert.Equal(CaptureOverlayResultKind.ClipboardDone, overlay.Result!.Kind);
                Assert.Equal("你好\n世界", overlay.Result.ClipboardText);
                Assert.Equal("你好\n世界", overlay.OcrTextForMain);
            }
            finally
            {
                overlay.Dispose();
            }
        });
    }

    [Fact]
    public void Toolbar_copy_failure_keeps_result_open_with_toast()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(24, 24, 28));
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 320, 200),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.SetSelectionForTests(new Rectangle(20, 20, 200, 60));
            overlay.ShowTranslatedResult(null, [new TranslationPair { Source = "hello", Target = "你好" }]);
            overlay.ClipboardWriterForTests = _ => false;

            overlay.CopyTranslationForTests();

            // Clipboard busy: do not close as if the copy succeeded — stay open and tell the user.
            Assert.Null(overlay.Result);
            Assert.False(overlay.IsDisposed);
            Assert.True(overlay.IsShowingResult);
            Assert.Contains("复制失败", overlay.StatusTextForTests);
        });
    }

    [Fact]
    public void Failure_card_is_anchored_to_selection_monitor_not_virtual_center()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(1600, 600, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(18, 20, 24));
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 1600, 600),
                Bitmap = (Bitmap)screen.Clone(),
            });
            // Two side-by-side monitors inside one virtual-desktop overlay.
            overlay.MonitorsForTests = [new Rectangle(0, 0, 800, 600), new Rectangle(800, 0, 800, 600)];

            var rightSel = new Rectangle(900, 220, 300, 80);
            overlay.SetSelectionForTests(rightSel);
            overlay.ShowFailure("未识别到文字");
            using (var painted = overlay.RenderToBitmapForTests())
            {
                var card = overlay.FailureCardForTests;
                // Regression: the card used to center on the whole virtual desktop (x≈650), landing on the other screen.
                Assert.True(card.X >= 800, $"failure card left the selection's monitor: {card}");
                Assert.True(card.Right <= 1600, $"failure card overflowed its monitor: {card}");
                Assert.False(card.IntersectsWith(rightSel), $"failure card covers selection: {card} vs {rightSel}");
                Assert.True(card.Top >= rightSel.Bottom, $"failure card should sit below selection: {card} vs {rightSel}");
                var px = painted.GetPixel(card.X + 12, card.Y + 12);
                Assert.True(px.R > 225 && px.G > 225 && px.B > 225,
                    $"expected painted light failure surface on the selection's monitor, got {px}");
            }

            // Left monitor selection stays on the left monitor.
            var leftSel = new Rectangle(120, 200, 320, 80);
            overlay.SetSelectionForTests(leftSel);
            overlay.ShowFailure("未识别到文字");
            var leftCard = overlay.FailureCardForTests;
            Assert.True(leftCard.Right <= 800, $"left-selection failure card drifted to the other screen: {leftCard}");
            Assert.False(leftCard.IntersectsWith(leftSel), $"failure card covers selection: {leftCard} vs {leftSel}");

            // Near the bottom edge it flips above the selection but stays on that monitor.
            var bottomSel = new Rectangle(900, 480, 300, 80);
            overlay.SetSelectionForTests(bottomSel);
            overlay.ShowFailure("未识别到文字");
            var bottomCard = overlay.FailureCardForTests;
            Assert.True(bottomCard.X >= 800 && bottomCard.Right <= 1600 && bottomCard.Bottom <= 600,
                $"bottom-edge failure card left its monitor: {bottomCard}");
            Assert.True(bottomCard.Bottom <= bottomSel.Top,
                $"bottom-edge failure card should flip above selection: {bottomCard} vs {bottomSel}");
            Assert.True(overlay.FailureRetryBoundsForTests.X >= bottomCard.X
                        && overlay.FailureRetryBoundsForTests.Right <= bottomCard.Right
                        && overlay.FailureRetryBoundsForTests.Bottom <= bottomCard.Bottom,
                "retry button must follow the repositioned card");
        });
    }

    [Fact]
    public void Usable_youdao_layout_image_is_drawn_instead_of_native_text()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(500, 300);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(20, 22, 26));
            using var layout = new Bitmap(360, 180);
            using (var g = Graphics.FromImage(layout)) g.Clear(Color.FromArgb(0, 170, 90));
            var png = LayoutImageFixtures.ToPngBytes(layout);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 500, 300),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = false;
            var sel = new Rectangle(40, 40, 360, 180);
            overlay.SetSelectionForTests(sel);
            overlay.ShowTranslatedResult(png,
            [
                new TranslationPair
                {
                    Source = "Hermes couldn't start",
                    Target = "赫尔墨斯无法启动",
                    Bounds = new TranslationBounds { X = 10, Y = 10, Width = 200, Height = 18 },
                },
            ]);

            Assert.True(overlay.HasUsableLayoutImage);
            using var painted = overlay.RenderToBitmapForTests();
            // Youdao's rendered layout image owns the selection (native text redraw must not run).
            var px = painted.GetPixel(sel.X + 60, sel.Y + 60);
            Assert.True(px.G > 140 && px.R < 60, $"expected layout image pixels, got {px}");
        });
    }

    [Fact]
    public void Compare_card_uses_youdao_layout_image_instead_of_self_typesetting()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 480);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(246, 248, 250));
            using var layout = new Bitmap(360, 180);
            using (var g = Graphics.FromImage(layout)) g.Clear(Color.FromArgb(16, 110, 220));
            var png = LayoutImageFixtures.ToPngBytes(layout);

            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 480),
                Bitmap = (Bitmap)screen.Clone(),
            });
            overlay.ShowCompareOverlay = true;
            var sel = new Rectangle(60, 220, 360, 180);
            overlay.SetSelectionForTests(sel);
            overlay.ShowTranslatedResult(png,
            [
                new TranslationPair
                {
                    Source = "Hermes couldn't start",
                    Target = "赫尔墨斯无法启动",
                    Bounds = new TranslationBounds { X = 10, Y = 10, Width = 200, Height = 18 },
                },
            ]);

            Assert.True(overlay.HasUsableLayoutImage);
            // 对照卡片宽高与选区一致（同版式），而不是按文字重排。
            Assert.Equal(sel.Width, overlay.TranslationCardWidthForTests);
            Assert.Equal(sel.Height, overlay.TranslationCardHeightForTests);
            var card = overlay.TranslationCardForTests;
            Assert.Equal(sel.Size, card.Size);

            using var painted = overlay.RenderToBitmapForTests();
            var px = painted.GetPixel(card.X + card.Width / 2, card.Y + card.Height / 2);
            Assert.True(px.B > 180 && px.R < 80, $"compare card should show layout image pixels, got {px}");
        });
    }

    [Fact]
    public void Loading_card_uses_light_winui_surface_and_avoids_selection()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(20, 22, 26));
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 400),
                Bitmap = (Bitmap)screen.Clone(),
            });
            var sel = new Rectangle(60, 40, 260, 90);
            overlay.SetSelectionForTests(sel);
            overlay.ShowLoading("识别并翻译中…");
            using var painted = overlay.RenderToBitmapForTests();

            var card = overlay.LoadingCardForTests;
            Assert.True(card.Width > 120 && card.Height is >= 36 and <= 56, $"unexpected loading card {card}");
            Assert.True(card.X >= 0 && card.Y >= 0 && card.Right <= 640 && card.Bottom <= 400, $"card off-screen {card}");
            Assert.False(card.IntersectsWith(sel), $"loading card covers selection: {card} vs {sel}");
            var px = painted.GetPixel(card.X + 5, card.Y + card.Height / 2);
            Assert.True(px.R > 225 && px.G > 225 && px.B > 225,
                $"expected light WinUI loading surface, got {px}");
        });
    }

    [Fact]
    public void Selection_shows_live_pixel_size_badge_above_selection()
    {
        RunSta(() =>
        {
            using var screen = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(150, 160, 170));
            using var overlay = new CaptureOverlayForm(new MonitorSnapshot
            {
                Bounds = new Rectangle(0, 0, 640, 400),
                Bitmap = (Bitmap)screen.Clone(),
            });
            var sel = new Rectangle(120, 90, 128, 83);
            overlay.SetSelectionForTests(sel, selecting: true);

            using var painted = overlay.RenderToBitmapForTests();
            var badge = overlay.SizeBadgeForTests;
            Assert.False(badge.IsEmpty);
            Assert.Equal(badge, overlay.LastSizeBadgeForTests);
            Assert.True(badge.Bottom <= sel.Top, $"size badge should sit above selection: {badge} vs {sel}");
            Assert.True(badge.Left >= 0 && badge.Top >= 0 && badge.Right <= 640 && badge.Bottom <= 400,
                $"size badge off screen: {badge}");
            Assert.True(badge.Width > 60);

            // Dark chip with light glyphs (e.g. 「128 × 83 px」).
            var bg = painted.GetPixel(badge.X + 4, badge.Y + badge.Height / 2);
            Assert.True(bg.R < 100 && bg.G < 100 && bg.B < 100, $"expected dark size chip, got {bg}");
            var bright = 0;
            for (var y = badge.Top; y < badge.Bottom; y++)
            for (var x = badge.Left; x < badge.Right; x++)
            {
                var c = painted.GetPixel(x, y);
                if (c.R > 210 && c.G > 210 && c.B > 210) bright++;
            }
            Assert.True(bright > 15, $"expected readable white size glyphs, got {bright} bright pixels");

            // Wider numbers → wider chip; results never show the selection badge.
            var wider = overlay.SizeBadgeForTests;
            overlay.SetSelectionForTests(new Rectangle(120, 90, 600, 200), selecting: true);
            var bigBadge = overlay.SizeBadgeForTests;
            Assert.True(bigBadge.Width > wider.Width, $"chip should grow with digits: {bigBadge} vs {wider}");

            overlay.SetSelectionForTests(sel, selecting: false);
            using var noBadge = overlay.RenderToBitmapForTests();
            Assert.True(overlay.LastSizeBadgeForTests.IsEmpty);
            // Badge chip no longer paints when not selecting (pixel reverts to dimmed screen).
            var above = noBadge.GetPixel(badge.X + 4, badge.Y + badge.Height / 2);
            Assert.True(above.R > bg.R + 15, $"badge should not paint when not selecting, got {above} vs chip {bg}");
        });
    }

    [Fact]
    public void Toolbar_opacity_modes_change_backdrop_visibility()
    {
        RunSta(() =>
        {
            int SampleR(OverlayToolbarOpacity mode)
            {
                using var screen = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(screen)) g.Clear(Color.FromArgb(220, 220, 220));
                using var overlay = new CaptureOverlayForm(new MonitorSnapshot
                {
                    Bounds = new Rectangle(0, 0, 640, 400),
                    Bitmap = (Bitmap)screen.Clone(),
                });
                overlay.ShowCompareOverlay = false;
                overlay.ToolbarOpacity = mode;
                overlay.SetSelectionForTests(new Rectangle(40, 40, 200, 40));
                overlay.ShowTranslatedResult(null, [new TranslationPair { Source = "hi", Target = "你好" }]);
                using var painted = overlay.RenderToBitmapForTests();
                var card = overlay.ToolbarCardForTests;
                Assert.False(card.IsEmpty);
                // Left inner padding of the card: backdrop only, no glyphs/buttons.
                return painted.GetPixel(card.X + 3, card.Y + card.Height / 2).R;
            }

            var opaque = SampleR(OverlayToolbarOpacity.Opaque);
            var translucent = SampleR(OverlayToolbarOpacity.Translucent);
            var transparent = SampleR(OverlayToolbarOpacity.Transparent);

            Assert.True(opaque > 225, $"opaque toolbar should be near-white card, got R={opaque}");
            Assert.True(translucent is > 130 and < 225,
                $"translucent toolbar should blend with backdrop, got R={translucent}");
            Assert.True(transparent < 140,
                $"transparent toolbar should not paint a backdrop, got R={transparent}");
            Assert.True(translucent > transparent + 40);
        });
    }

    [Fact]
    public void Overlay_wires_toolbar_opacity_from_settings()
    {
        var src = TestSource.Fixture("CaptureService.cs");
        Assert.Contains("overlay.ToolbarOpacity = settings.ToolbarOpacity", src, StringComparison.Ordinal);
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
