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
    public void Compare_off_prefers_native_replace_over_white_veil()
    {
        var body = TestSource.MethodBody(TestSource.Fixture("CaptureOverlayForm.cs"), "void DrawTranslationInSelection");
        Assert.Contains("DrawImage(_screen", body, StringComparison.Ordinal);
        Assert.Contains("NativeTextReplace.TryPaint", body, StringComparison.Ordinal);
        // 白纱仅退路，不得作为首选盖满选区。
        Assert.Contains("FromArgb(210", body, StringComparison.Ordinal);
        var nativeAt = body.IndexOf("NativeTextReplace.TryPaint", StringComparison.Ordinal);
        var veilAt = body.IndexOf("FromArgb(210", StringComparison.Ordinal);
        Assert.True(nativeAt >= 0 && veilAt > nativeAt, "native replace must run before white veil fallback");
        Assert.DoesNotContain("FillPath(_whiteBrush", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_card_samples_ink_and_prefers_above_like_youdao()
    {
        var src = TestSource.Fixture("CaptureOverlayForm.cs");
        Assert.Contains("DrawCompareCard", src, StringComparison.Ordinal);
        Assert.Contains("DrawFrostedGlassCard", src, StringComparison.Ordinal);
        Assert.Contains("NativeTextReplace.ResultFontPixels(_pairs)", src, StringComparison.Ordinal);
        var layout = TestSource.MethodBody(src, "Rectangle LayoutTranslationCard");
        Assert.Contains("yAbove", layout, StringComparison.Ordinal);
        var measure = TestSource.MethodBody(src, "int MeasureTranslationHeight");
        Assert.Contains("SingleLine", measure, StringComparison.Ordinal);
        Assert.Contains("_targetText.Trim().Length <= 24", measure, StringComparison.Ordinal);
        Assert.Contains("GraphicsUnit.Pixel", src, StringComparison.Ordinal);
        var width = TestSource.MethodBody(src, "int IdealCardWidth");
        Assert.Contains("_selection.Width", width, StringComparison.Ordinal);
        Assert.Contains("!IsThinCompareLine()", width, StringComparison.Ordinal);
        Assert.DoesNotContain("480", width, StringComparison.Ordinal);
        var toolbar = TestSource.MethodBody(src, "void LayoutToolbar");
        Assert.Contains("stackBottom", toolbar, StringComparison.Ordinal);
        Assert.Contains("IntersectsWith", toolbar, StringComparison.Ordinal);
        var frost = TestSource.MethodBody(src, "void DrawFrostedGlassCard");
        // Tip samples selection wallpaper — never blit source glyphs under the card.
        Assert.Contains("CompareBackground", frost, StringComparison.Ordinal);
        Assert.DoesNotContain("src.Width / 10", frost, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_off_with_text_must_prefer_plain_over_region_chips()
    {
        var src = TestSource.Fixture("CaptureOverlayForm.cs");
        var body = TestSource.MethodBody(
            src,
            "void DrawLaidOutTranslation(Graphics g, Rectangle dest, bool fillSelection, Color? ink = null)");
        Assert.Contains("DrawPlainTranslation", body, StringComparison.Ordinal);
        Assert.Contains("LayoutImageHeuristics.ShouldSkip", body, StringComparison.Ordinal);
        Assert.DoesNotContain("TryDrawRegionTexts", body, StringComparison.Ordinal);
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
        // 矮选区不得钳死卡片高度，否则长译文变省略号。
        Assert.DoesNotContain("_selection.Height * 1.4", body, StringComparison.Ordinal);
        Assert.Contains("IdealCardWidth", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_translation_uses_word_wrap_not_line_ellipsis_loop()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("CaptureOverlayForm.cs"),
            "void DrawPlainTranslation(Graphics g, Rectangle dest, bool thin, Color? ink = null)");
        Assert.Contains("TextRenderer.DrawText", body, StringComparison.Ordinal);
        Assert.Contains("WordBreak", body, StringComparison.Ordinal);
        Assert.DoesNotContain("EllipsisWord", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_translate_shows_youdao_before_optional_polish()
    {
        var src = TestSource.Fixture("CaptureService.cs");
        Assert.Contains("polishTargets: mode == CaptureMode.Translate", src, StringComparison.Ordinal);
        Assert.Contains("CaptureTranslationPolish", src, StringComparison.Ordinal);
        Assert.Contains("LangResolve.Resolve(", src, StringComparison.Ordinal);
        Assert.Contains("TextTranslateEngine.Llm", src, StringComparison.Ordinal);
        Assert.Contains("BingTranslateClient", src, StringComparison.Ordinal);
        // 先 ShowTranslatedResult，再润色；不再卡「润色译文…」首屏。
        var body = TestSource.MethodBody(src, "TranslationResponse TranslateWhilePumping");
        Assert.Contains("!polishTargets", body, StringComparison.Ordinal);
        Assert.Contains("ShouldSkipPolish", body, StringComparison.Ordinal);
        Assert.DoesNotContain("润色译文", body, StringComparison.Ordinal);
        var showAt = body.IndexOf("ShowTranslatedResult", StringComparison.Ordinal);
        var polishAt = body.IndexOf("PolishWhilePumping", StringComparison.Ordinal);
        Assert.True(showAt >= 0 && polishAt > showAt, "must paint Youdao result before polish");
    }

    [Fact]
    public void Capture_uses_youdao_layout_image_instead_of_polishing_it()
    {
        var body = TestSource.MethodBody(TestSource.Fixture("CaptureService.cs"), "TranslationResponse TranslateWhilePumping");
        var imageGuard = body.IndexOf("overlay.HasUsableLayoutImage", StringComparison.Ordinal);
        var polish = body.IndexOf("PolishWhilePumping", StringComparison.Ordinal);
        Assert.True(imageGuard >= 0, "TranslateWhilePumping must check overlay.HasUsableLayoutImage");
        Assert.True(polish > imageGuard, "usable layout image must short-circuit Bing/LLM polish");
    }

    [Fact]
    public void AppServices_wires_shared_bing_llm_into_capture()
    {
        var body = TestSource.MethodBody(TestSource.Fixture("AppServices.cs"), "public AppServices()");
        Assert.Contains("new CaptureService(Youdao, Store, _bingTranslate, _llmTranslate)", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_restores_main_only_on_copy_send_to_main()
    {
        var src = TestSource.Fixture("AppServices.cs");
        var body = TestSource.MethodBody(src, "Task<CaptureSessionResult> BeginCaptureAsync");
        // 默认 false：看完 overlay 不弹主窗；点复制 ApplyToMain 才 showMainAfter = true。
        Assert.Contains("var showMainAfter = false", body, StringComparison.Ordinal);
        Assert.Contains("showMainAfter = true", body, StringComparison.Ordinal);
        Assert.True(Regex.IsMatch(
            body,
            @"ApplyToMain[\s\S]{0,400}?showMainAfter\s*=\s*true",
            RegexOptions.Multiline));
        Assert.DoesNotContain("showMainAfter = wasShown", body, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_snap_uses_tight_content_height()
    {
        var snap = TestSource.MethodBody(
            TestSource.Fixture("MainWindow.xaml.cs"),
            "public void SnapToContent");
        Assert.Contains("MeasureTightContentHeight", snap, StringComparison.Ordinal);
        Assert.Contains("desiredClientPx - titleBarPx", snap, StringComparison.Ordinal);
        Assert.Contains("ResizeClient(new Windows.Graphics.SizeInt32(w, requestPx))", snap, StringComparison.Ordinal);
        var page = TestSource.Fixture("MainPage.xaml.cs");
        Assert.Contains("MeasureTightContentHeight", page, StringComparison.Ordinal);
        Assert.Contains("FitDictListHeight", page, StringComparison.Ordinal);
        Assert.Contains("ProbePaneTextHeight", page, StringComparison.Ordinal);
        Assert.Contains("InputContentArea.MinHeight = shared", page, StringComparison.Ordinal);
        Assert.Contains("OutputContentArea.MinHeight = shared", page, StringComparison.Ordinal);
        // Analytical snap — never trust TextBox/ItemsControl DesiredSize under infinite measure.
        Assert.Contains("MeasurePaneRowHeight", page, StringComparison.Ordinal);
        Assert.Contains("MeasureDictPanelHeight", page, StringComparison.Ordinal);
        Assert.Contains("PopulateDictSenses", page, StringComparison.Ordinal);
        Assert.Contains("DictSenseRowHeightDip", page, StringComparison.Ordinal);
        // Empty panes must keep a fixed floor — not collapse to 28/32 every open.
        Assert.Contains("Math.Max(80, Math.Max", page, StringComparison.Ordinal);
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
