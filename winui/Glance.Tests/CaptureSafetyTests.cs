using System.Text.RegularExpressions;
using Glance.Capture;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// Regression gates for screenshot-translate whiteouts and tray/main focus stealing.
/// </summary>
public class CaptureSafetyTests
{
    [Fact]
    public void Mostly_blank_bitmap_is_detected()
    {
        using var white = LayoutImageFixtures.Solid(System.Drawing.Color.White);
        Assert.True(LayoutImageHeuristics.LooksMostlyBlank(white));
        Assert.True(LayoutImageHeuristics.ShouldSkip(white));

        using var ink = LayoutImageFixtures.WhiteWithInkBlock();
        Assert.False(LayoutImageHeuristics.LooksMostlyBlank(ink));
        Assert.False(LayoutImageHeuristics.ShouldSkip(ink));
    }

    [Fact]
    public void Empty_inpaint_bars_on_dark_ui_are_detected()
    {
        using var bmp = LayoutImageFixtures.EmptyInpaint();
        Assert.False(LayoutImageHeuristics.LooksMostlyBlank(bmp));
        Assert.True(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
        Assert.True(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    [Fact]
    public void Real_diagram_with_ink_is_not_skipped()
    {
        using var bmp = LayoutImageFixtures.DiagramWithInk();
        Assert.False(LayoutImageHeuristics.LooksLikeEmptyInpaint(bmp));
        Assert.False(LayoutImageHeuristics.ShouldSkip(bmp));
    }

    [Fact]
    public void Compare_off_must_keep_original_under_veil()
    {
        var body = TestSource.MethodBody(TestSource.Fixture("CaptureOverlayForm.cs"), "void DrawTranslationInSelection");
        Assert.Contains("DrawImage(_screen", body, StringComparison.Ordinal);
        Assert.Contains("FromArgb(210", body, StringComparison.Ordinal);
        Assert.DoesNotContain("FillPath(_cardFill", body, StringComparison.Ordinal);
        Assert.DoesNotContain("FillPath(_whiteBrush", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_off_with_text_must_prefer_plain_over_region_chips()
    {
        var src = TestSource.Fixture("CaptureOverlayForm.cs");
        var body = TestSource.MethodBody(
            src,
            "void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection)");
        Assert.Contains("DrawPlainTranslation", body, StringComparison.Ordinal);
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", body, StringComparison.Ordinal);
        Assert.Contains("!fillSelection", body, StringComparison.Ordinal);
        Assert.Contains("TryDrawRegionTexts", body, StringComparison.Ordinal);
        // Explicit flag — do not infer fillSelection from Rectangle equality.
        Assert.Contains("fillSelection: true", src, StringComparison.Ordinal);
        Assert.Contains("fillSelection: false", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Blank_layout_images_must_not_drive_card_height()
    {
        var body = TestSource.MethodBody(TestSource.Fixture("CaptureOverlayForm.cs"), "int MeasureTranslationHeight");
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", body, StringComparison.Ordinal);
        Assert.Contains("_targetText", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyToMain_must_not_force_show_hidden_main_window()
    {
        var src = TestSource.Fixture("AppServices.cs");
        var body = TestSource.MethodBody(src, "Task<CaptureSessionResult> BeginCaptureAsync");
        Assert.Contains("showMainAfter = wasShown", body, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(
            body,
            @"ApplyToMain[\s\S]{0,400}?showMainAfter\s*=\s*true",
            RegexOptions.Multiline));
    }

    [Fact]
    public void Win_key_block_is_wired()
    {
        var src = TestSource.Fixture("AppServices.cs");
        Assert.Contains("WinKeyBlockService", src, StringComparison.Ordinal);
        Assert.Contains("ApplyWinKeyBlock", src, StringComparison.Ordinal);
        Assert.Contains("DisableWinKey", src, StringComparison.Ordinal);
    }
}
