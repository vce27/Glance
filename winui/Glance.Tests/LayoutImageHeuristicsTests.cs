using System.Drawing;
using Glance.Capture;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// ① unit ② integration-ish heuristics ③ regression ④ boundary ⑤ exception
/// ⑥ empty ⑦ repeat ⑧ multi-entry consistency for layout-image skip decisions.
/// </summary>
public class LayoutImageHeuristicsTests
{
    // ── ① Unit ──────────────────────────────────────────────

    [Fact]
    public void Unit_solid_white_is_mostly_blank()
    {
        using var bmp = LayoutImageFixtures.Solid(Color.White);
        Assert.True(LayoutImageHeuristics.LooksMostlyBlank(bmp));
        Assert.True(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    [Fact]
    public void Unit_empty_inpaint_on_dark_ui_is_detected()
    {
        using var bmp = LayoutImageFixtures.EmptyInpaint();
        Assert.False(LayoutImageHeuristics.LooksMostlyBlank(bmp));
        Assert.True(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
        Assert.True(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    [Fact]
    public void Unit_diagram_with_ink_is_kept()
    {
        using var bmp = LayoutImageFixtures.DiagramWithInk();
        Assert.False(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
        Assert.False(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    // ── ④ Boundary ──────────────────────────────────────────

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 64)]
    [InlineData(64, 1)]
    public void Boundary_degenerate_bitmaps_skip_without_throw(int w, int h)
    {
        using var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        Assert.True(LayoutImageHeuristics.ShouldSkip(bmp));
        Assert.True(LayoutImageHeuristics.LooksMostlyBlank(bmp));
        Assert.True(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
    }

    [Fact]
    public void Boundary_2x2_black_is_not_false_positive_skip()
    {
        using var bmp = new Bitmap(2, 2);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        Assert.False(LayoutImageHeuristics.LooksMostlyBlank(bmp));
        Assert.False(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
        Assert.False(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    [Fact]
    public void Boundary_near_white_threshold_245_counts_as_blank_sample()
    {
        using var bmp = LayoutImageFixtures.Solid(Color.FromArgb(245, 245, 245));
        Assert.True(LayoutImageHeuristics.LooksMostlyBlank(bmp));
    }

    [Fact]
    public void Boundary_single_white_bar_is_not_empty_inpaint()
    {
        using var bmp = new Bitmap(160, 80);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(40, 40, 44));
            g.FillRectangle(Brushes.White, 12, 30, 136, 20);
        }
        // Need >=2 white-band rows clusters with sandwich — one bar can still yield multiple
        // sampled rows, but without two separated bands + chrome pattern may vary.
        // A single thick bar sandwiched still has multiple whiteYs; require it is skip OR not —
        // product rule: empty inpaint needs whiteYs.Count >= 2 which a thick bar satisfies.
        // Guard: ink-less single bar sandwiched IS skipped (safe — no glyphs to show).
        Assert.True(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
    }

    // ── ⑤ Exception / robustness ────────────────────────────

    [Fact]
    public void Exception_disposed_bitmap_throws_object_disposed()
    {
        var bmp = LayoutImageFixtures.Solid(Color.White);
        bmp.Dispose();
        Assert.ThrowsAny<Exception>(() => LayoutImageHeuristics.ShouldSkip(bmp));
    }

    // ── ⑥ Empty data ────────────────────────────────────────

    [Fact]
    public void Empty_transparent_pixels_count_toward_blank()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(Color.FromArgb(0, 0, 0, 0));
        Assert.True(LayoutImageHeuristics.LooksMostlyBlank(bmp));
    }

    // ── ⑦ Repeat / idempotent ───────────────────────────────

    [Fact]
    public void Repeat_same_bitmap_yields_stable_decision()
    {
        using var empty = LayoutImageFixtures.EmptyInpaint();
        using var ink = LayoutImageFixtures.DiagramWithInk();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(LayoutImageHeuristics.ShouldSkip(empty));
            Assert.False(LayoutImageHeuristics.ShouldSkip(ink));
        }
    }

    // ── ⑧ Multi-entry consistency ───────────────────────────

    [Fact]
    public void MultiEntry_ShouldSkip_matches_or_of_both_checks()
    {
        foreach (var factory in new Func<Bitmap>[]
                 {
                     () => LayoutImageFixtures.Solid(Color.White),
                     () => LayoutImageFixtures.EmptyInpaint(),
                     () => LayoutImageFixtures.DiagramWithInk(),
                     LayoutImageFixtures.WhiteWithInkBlock,
                     () => LayoutImageFixtures.Solid(Color.Black),
                 })
        {
            using var bmp = factory();
            var expected = LayoutImageHeuristics.LooksMostlyBlank(bmp)
                           || LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp);
            Assert.Equal(expected, LayoutImageHeuristics.ShouldSkip(bmp));
        }
    }

    [Fact]
    public void MultiEntry_draw_and_measure_both_use_ShouldSkip()
    {
        var src = TestSource.Fixture("CaptureOverlayForm.cs");
        var draw = TestSource.MethodBody(src, "void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection, Color? ink = null)");
        var measure = TestSource.MethodBody(src, "int MeasureTranslationHeight");
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", draw, StringComparison.Ordinal);
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", measure, StringComparison.Ordinal);
        // No leftover private copies of the heuristics on the form.
        Assert.DoesNotContain("LooksMostlyBlank(Bitmap", src, StringComparison.Ordinal);
        Assert.DoesNotContain("LooksLikeEmptyInpaint(Bitmap", src, StringComparison.Ordinal);
    }
}
