using System.Text.RegularExpressions;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// Regression gates for the system-wide mouse stall + broken copy/paste bugs.
/// Fail these if划词 ever blocks the LL hook thread or empties the clipboard on probe.
/// </summary>
[Collection("Clipboard")]
public class WordCaptureSafetyTests
{
    private static string ServiceSource() => TestSource.Fixture("WordCaptureService.cs");

    [Fact]
    public void HookCallback_must_not_sleep_or_touch_clipboard()
    {
        var body = TestSource.MethodBody(ServiceSource(), "IntPtr HookCallback");
        Assert.DoesNotContain("Thread.Sleep", body, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyClipboard(", body, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenClipboard", body, StringComparison.Ordinal);
        Assert.DoesNotContain("keybd_event", body, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectionClipboard", body, StringComparison.Ordinal);
        Assert.Contains("_pump.Post", body, StringComparison.Ordinal);
        Assert.Contains("WmAppCapture", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_dispatch_must_leave_hook_thread()
    {
        var src = ServiceSource();
        Assert.Contains("glance-word-capture-work", src, StringComparison.Ordinal);
        Assert.Contains("_captureBusy", src, StringComparison.Ordinal);
        Assert.Contains("LowLevelHookThread", src, StringComparison.Ordinal);
        var pump = TestSource.MethodBody(src, "bool OnPumpMessage");
        Assert.Contains("new Thread", pump, StringComparison.Ordinal);
        Assert.Contains("TryCapture", pump, StringComparison.Ordinal);
        Assert.Contains("ApartmentState.STA", pump, StringComparison.Ordinal);
        Assert.Contains("WmAppCapture", pump, StringComparison.Ordinal);
    }

    [Fact]
    public void WmCopy_must_not_empty_clipboard_before_probe()
    {
        var src = ServiceSource();
        var wm = TestSource.MethodBody(src, "string? TryCopyViaWmCopy");

        Assert.DoesNotContain("EmptyClipboard(", wm, StringComparison.Ordinal);
        Assert.Contains("CanSafelyProbeCopy", wm, StringComparison.Ordinal);
        Assert.Contains("ShouldRestoreAfterSteal", wm, StringComparison.Ordinal);
        Assert.Contains("IsOwnProcessWindow", wm, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_must_not_synthesize_ctrl_c()
    {
        var src = ServiceSource();
        Assert.DoesNotContain("keybd_event", src, StringComparison.Ordinal);
        Assert.DoesNotContain("StealSelectionText", src, StringComparison.Ordinal);
        var capture = TestSource.MethodBody(src, "void TryCapture");
        Assert.Contains("IsOwnProcessWindow", capture, StringComparison.Ordinal);
        Assert.Contains("UiaSelectionReader.TryRead", capture, StringComparison.Ordinal);
        Assert.Contains("TryCopyViaWmCopy", capture, StringComparison.Ordinal);
    }

    [Fact]
    public void Keyboard_hook_only_when_double_ctrl()
    {
        var src = ServiceSource();
        Assert.Contains("WmAppSyncKbHook", src, StringComparison.Ordinal);
        Assert.Contains("SyncKeyboardHook", src, StringComparison.Ordinal);
        var ensure = TestSource.MethodBody(src, "void EnsureStarted");
        Assert.Contains("WordCaptureMode.DoubleCtrl", ensure, StringComparison.Ordinal);
        Assert.Contains("_kbHook", ensure, StringComparison.Ordinal);
    }

    [Fact]
    public void ShouldRestore_requires_stolen_text()
    {
        Assert.False(SelectionClipboard.ShouldRestoreAfterSteal(null, SelectionClipboard.SequenceNumber()));
    }

    [Fact]
    public void MinDrag_is_above_click_jitter()
    {
        var src = ServiceSource();
        var m = Regex.Match(src, @"MinDragPx\s*=\s*(\d+)");
        Assert.True(m.Success);
        Assert.True(int.Parse(m.Groups[1].Value) >= 12);
    }

    [SkippableFact]
    public void Failed_probe_must_preserve_existing_clipboard_text()
    {
        Skip.If(!ProbeClipboardWritable(), "clipboard locked by another process (e.g. GameViewer)");

        TestSource.RunSta(() =>
        {
            const string marker = "glance-clipboard-regression-keep-me";
            Assert.True(SelectionClipboard.TryRestoreUnicodeText(marker), "setup: could not set clipboard");
            Assert.Equal(marker, SelectionClipboard.SnapshotUnicodeText());

            var previous = SelectionClipboard.SnapshotUnicodeText();
            Assert.Equal(marker, previous);
            var stolen = SelectionClipboard.WaitForChangedUnicodeText(previous, attempts: 3, sleepMs: 5, out var seq);
            // External clipboard writers can flip mid-poll; same marker means "no steal".
            if (stolen == marker) stolen = null;
            Assert.Null(stolen);
            Assert.False(SelectionClipboard.ShouldRestoreAfterSteal(stolen, seq));
            Assert.Equal(marker, SelectionClipboard.SnapshotUnicodeText());
        });
    }

    [SkippableFact]
    public void Restore_roundtrip_keeps_unicode_text()
    {
        Skip.If(!ProbeClipboardWritable(), "clipboard locked by another process (e.g. GameViewer)");

        TestSource.RunSta(() =>
        {
            const string original = "glance-restore-roundtrip-原";
            Assert.True(SelectionClipboard.TryRestoreUnicodeText(original), "setup original");
            Assert.Equal(original, SelectionClipboard.SnapshotUnicodeText());

            Assert.True(SelectionClipboard.TryRestoreUnicodeText("glance-temp-stolen"), "setup stolen");
            Assert.Equal("glance-temp-stolen", SelectionClipboard.SnapshotUnicodeText());

            Assert.True(SelectionClipboard.TryRestoreUnicodeText(original), "restore original");
            Assert.Equal(original, SelectionClipboard.SnapshotUnicodeText());
        });
    }

    [Fact]
    public void Word_card_actions_use_large_visible_buttons()
    {
        var xaml = TestSource.Fixture("WordCaptureWindow.xaml");
        // Previous 26px buttons + 0.55 opacity 10-12px glyphs were nearly invisible on the card.
        Assert.Contains("WordCardIconButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("WordCardFavoriteButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Width\" Value=\"36\" />", xaml, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Height\" Value=\"36\" />", xaml, StringComparison.Ordinal);
        Assert.Contains("Opacity=\"0.9\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("GlancePaneActionButtonStyle", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("GlanceFavoriteToggleStyle", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Width=\"26\" Height=\"26\"", xaml, StringComparison.Ordinal);

        var cs = TestSource.Fixture("WordCaptureWindow.xaml.cs");
        Assert.DoesNotContain("PinButton.Opacity = _pinned ? 1 : 0.75", cs, StringComparison.Ordinal);
    }

    private static bool ProbeClipboardWritable()
    {
        var ok = false;
        TestSource.RunSta(() => ok = SelectionClipboard.TryRestoreUnicodeText("glance-clipboard-probe-" + Guid.NewGuid().ToString("N")));
        return ok;
    }
}
