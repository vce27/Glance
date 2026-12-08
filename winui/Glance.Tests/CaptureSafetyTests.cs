using System.Drawing;
using System.Text.RegularExpressions;
using Glance.Capture;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// Regression gates for screenshot-translate whiteouts and tray/main focus stealing.
/// </summary>
public class CaptureSafetyTests
{
    private static string Fixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"fixture missing: {name}", path);
        return File.ReadAllText(path);
    }

    [Fact]
    public void Mostly_blank_bitmap_is_detected()
    {
        using var white = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(white))
            g.Clear(Color.White);
        Assert.True(CaptureOverlayForm.LooksMostlyBlank(white));

        using var ink = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(ink))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Black, 8, 8, 40, 40);
        }
        Assert.False(CaptureOverlayForm.LooksMostlyBlank(ink));
    }

    [Fact]
    public void Compare_off_must_keep_original_under_veil()
    {
        var body = MethodBody(Fixture("CaptureOverlayForm.cs"), "void DrawTranslationInSelection");
        Assert.Contains("DrawImage(_screen", body, StringComparison.Ordinal);
        Assert.Contains("FromArgb(210", body, StringComparison.Ordinal);
        Assert.DoesNotContain("FillPath(_cardFill", body, StringComparison.Ordinal);
        Assert.DoesNotContain("FillPath(_whiteBrush", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Blank_layout_images_must_not_drive_card_height()
    {
        var body = MethodBody(Fixture("CaptureOverlayForm.cs"), "int MeasureTranslationHeight");
        Assert.Contains("LooksMostlyBlank", body, StringComparison.Ordinal);
        Assert.Contains("_targetText", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyToMain_must_not_force_show_hidden_main_window()
    {
        var src = Fixture("AppServices.cs");
        var body = MethodBody(src, "Task<CaptureSessionResult> BeginCaptureAsync");
        Assert.Contains("showMainAfter = wasShown", body, StringComparison.Ordinal);
        // Must not assign showMainAfter = true on ApplyToMain (old bug).
        Assert.False(Regex.IsMatch(
            body,
            @"ApplyToMain[\s\S]{0,400}?showMainAfter\s*=\s*true",
            RegexOptions.Multiline));
    }

    [Fact]
    public void Win_key_block_is_wired()
    {
        var src = Fixture("AppServices.cs");
        Assert.Contains("WinKeyBlockService", src, StringComparison.Ordinal);
        Assert.Contains("ApplyWinKeyBlock", src, StringComparison.Ordinal);
        Assert.Contains("DisableWinKey", src, StringComparison.Ordinal);
    }

    private static string MethodBody(string source, string signatureNeedle)
    {
        var start = source.IndexOf(signatureNeedle, StringComparison.Ordinal);
        Assert.True(start >= 0, $"signature '{signatureNeedle}' not found");
        var brace = source.IndexOf('{', start);
        Assert.True(brace > 0);
        var depth = 0;
        for (var i = brace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source[brace..(i + 1)];
            }
        }
        throw new InvalidOperationException($"unbalanced braces after {signatureNeedle}");
    }
}
