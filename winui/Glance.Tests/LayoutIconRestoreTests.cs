using System.Drawing;
using System.Drawing.Imaging;
using Glance.Capture;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class LayoutIconRestoreTests
{
    [Theory]
    [InlineData("L", "L", true)]
    [InlineData("D", "D", true)]
    [InlineData("⚠", "⚠", false)]
    [InlineData("OK", "确定", false)]
    [InlineData("Retry", "重试", false)]
    [InlineData("Hermes", "赫尔墨斯", false)]
    public void Icon_like_pairs_are_short_ascii_misreads(string src, string tgt, bool expected)
    {
        var pair = new TranslationPair { Source = src, Target = tgt };
        Assert.Equal(expected, LayoutIconRestore.IsIconLikePair(pair));
    }

    [Fact]
    public void Compute_restores_compact_icons_outside_text_boxes()
    {
        using var screen = new Bitmap(240, 160);
        using (var g = Graphics.FromImage(screen))
        {
            g.Clear(Color.White);
            using var icon = new SolidBrush(Color.FromArgb(230, 120, 40));
            g.FillRectangle(icon, 30, 70, 14, 14); // icon in screen coords → local (10,10)
            using var ink = new SolidBrush(Color.FromArgb(30, 30, 30));
            g.FillRectangle(ink, 80, 74, 100, 6); // original text glyphs
            g.FillRectangle(ink, 80, 84, 80, 6);
        }

        var sel = new Rectangle(20, 60, 200, 80);
        var pairs = new List<TranslationPair>
        {
            new()
            {
                Source = "Hermes couldn't start",
                Target = "赫尔墨斯无法启动",
                Bounds = new TranslationBounds { X = 40, Y = 10, Width = 130, Height = 24 },
            },
        };

        var regions = LayoutIconRestore.Compute(screen, sel, pairs);
        Assert.Contains(regions, r => r.Contains(37, 77));
        // Nothing inside the translated text box may be restored (would bring back English).
        var textBox = new Rectangle(60, 70, 130, 24);
        Assert.DoesNotContain(regions, r => r.IntersectsWith(textBox));
    }

    [Fact]
    public void Compute_ignores_long_thin_borders()
    {
        using var screen = new Bitmap(200, 120);
        using (var g = Graphics.FromImage(screen))
        {
            g.Clear(Color.White);
            using var border = new SolidBrush(Color.FromArgb(180, 180, 180));
            g.FillRectangle(border, 20, 20, 3, 70); // thin vertical divider
        }
        var regions = LayoutIconRestore.Compute(screen, new Rectangle(0, 0, 200, 120), []);
        Assert.DoesNotContain(regions, r => r.Height > 20);
    }

    [Fact]
    public void Compare_and_selection_paint_restore_original_icons_over_layout_image()
    {
        Exception? err = null;
        var t = new Thread(() =>
        {
            try
            {
                using var screen = new Bitmap(240, 160);
                using (var g = Graphics.FromImage(screen))
                {
                    g.Clear(Color.FromArgb(246, 248, 250));
                    using var icon = new SolidBrush(Color.FromArgb(230, 120, 40));
                    g.FillRectangle(icon, 30, 70, 14, 14);
                    using var ink = new SolidBrush(Color.FromArgb(30, 30, 30));
                    g.FillRectangle(ink, 80, 74, 100, 6);
                }

                using var layout = new Bitmap(200, 80);
                using (var g = Graphics.FromImage(layout))
                {
                    g.Clear(Color.FromArgb(0, 170, 90));
                    using var bad = new SolidBrush(Color.Black);
                    g.FillRectangle(bad, 10, 10, 14, 14); // Youdao's misread "L" glyph
                }
                var png = LayoutImageFixtures.ToPngBytes(layout);
                var pairs = new List<TranslationPair>
                {
                    new() { Source = "L", Target = "L", Bounds = new TranslationBounds { X = 10, Y = 10, Width = 14, Height = 14 } },
                    new()
                    {
                        Source = "Hermes couldn't start",
                        Target = "赫尔墨斯无法启动",
                        Bounds = new TranslationBounds { X = 40, Y = 10, Width = 130, Height = 24 },
                    },
                };

                void Check(bool compare)
                {
                    using var overlay = new CaptureOverlayForm(new MonitorSnapshot
                    {
                        Bounds = new Rectangle(0, 0, 240, 160),
                        Bitmap = (Bitmap)screen.Clone(),
                    });
                    overlay.ShowCompareOverlay = compare;
                    overlay.SetSelectionForTests(new Rectangle(20, 60, 200, 80));
                    overlay.ShowTranslatedResult(png, pairs);
                    Assert.Contains(overlay.IconRestoreRegionsForTests, r => r.IntersectsWith(new Rectangle(30, 70, 14, 14)));
                    using var painted = overlay.RenderToBitmapForTests();

                    var target = compare ? overlay.TranslationCardForTests : new Rectangle(20, 60, 200, 80);
                    // Icon sits at local (10,10) of the selection; sample its center in the target rect.
                    var ix = target.X + (int)Math.Round((30 + 7 - 20) * target.Width / 200.0);
                    var iy = target.Y + (int)Math.Round((70 + 7 - 60) * target.Height / 80.0);
                    var iconPx = painted.GetPixel(ix, iy);
                    Assert.True(iconPx.R > 180 && iconPx.G is > 80 and < 170 && iconPx.B < 90,
                        $"compare={compare}: expected original orange icon, got {iconPx}");

                    // Layout image still owns the rest of the text area.
                    var lx = target.X + (int)Math.Round((150 - 20) * target.Width / 200.0);
                    var ly = target.Y + (int)Math.Round((70 - 60) * target.Height / 80.0);
                    var layoutPx = painted.GetPixel(lx, ly);
                    Assert.True(layoutPx.G > 120 && layoutPx.R < 80,
                        $"compare={compare}: expected layout image pixels, got {layoutPx}");
                }

                Check(compare: false);
                Check(compare: true);
            }
            catch (Exception e)
            {
                err = e;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err != null) throw err;
    }
}
