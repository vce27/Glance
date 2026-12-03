using System.Text.RegularExpressions;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// Regression gates for the system-wide mouse stall + broken copy/paste bugs.
/// Fail these if划词 ever blocks the LL hook thread or empties the clipboard on probe.
/// </summary>
public class WordCaptureSafetyTests
{
    private static string ServiceSource()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "WordCaptureService.cs");
        if (!File.Exists(path))
            throw new FileNotFoundException("WordCaptureService.cs fixture missing from test output.", path);
        return File.ReadAllText(path);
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

    [Fact]
    public void Policy_forbids_emptying_clipboard_before_probe()
    {
        Assert.False(SelectionClipboard.MayEmptyClipboardBeforeProbe);
    }

    [Fact]
    public void HookCallback_must_not_sleep_or_touch_clipboard()
    {
        var body = MethodBody(ServiceSource(), "IntPtr HookCallback");
        Assert.DoesNotContain("Thread.Sleep", body, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyClipboard(", body, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenClipboard", body, StringComparison.Ordinal);
        Assert.DoesNotContain("keybd_event", body, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectionClipboard", body, StringComparison.Ordinal);
        Assert.Contains("PostThreadMessage", body, StringComparison.Ordinal);
        Assert.Contains("WmAppCapture", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_dispatch_must_leave_hook_thread()
    {
        var src = ServiceSource();
        Assert.Contains("glance-word-capture-work", src, StringComparison.Ordinal);
        Assert.Contains("_captureBusy", src, StringComparison.Ordinal);
        var threadMain = MethodBody(src, "void ThreadMain");
        Assert.Contains("new Thread", threadMain, StringComparison.Ordinal);
        Assert.Contains("TryCapture", threadMain, StringComparison.Ordinal);
        Assert.Contains("ApartmentState.STA", threadMain, StringComparison.Ordinal);
        Assert.Contains("WmAppCapture", threadMain, StringComparison.Ordinal);
    }

    [Fact]
    public void Steal_and_WmCopy_must_not_empty_clipboard_before_probe()
    {
        var src = ServiceSource();
        var steal = MethodBody(src, "string? StealSelectionText");
        var wm = MethodBody(src, "string? TryCopyViaWmCopy");

        Assert.DoesNotContain("EmptyClipboard(", steal, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyClipboard(", wm, StringComparison.Ordinal);
        Assert.Contains("SelectionClipboard", steal, StringComparison.Ordinal);
        Assert.Contains("SelectionClipboard", wm, StringComparison.Ordinal);
        Assert.Contains("ShouldRestoreAfterSteal", steal, StringComparison.Ordinal);
        Assert.Contains("ShouldRestoreAfterSteal", wm, StringComparison.Ordinal);
    }

    [Fact]
    public void Keyboard_hook_only_when_double_ctrl()
    {
        var src = ServiceSource();
        Assert.Contains("WmAppSyncKbHook", src, StringComparison.Ordinal);
        Assert.Contains("SyncKeyboardHook", src, StringComparison.Ordinal);
        var threadMain = MethodBody(src, "void ThreadMain");
        Assert.Matches(
            new Regex(@"if\s*\(\s*_mode\s*==\s*WordCaptureMode\.DoubleCtrl\s*\)\s*_kbHook\s*="),
            threadMain);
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

        RunSta(() =>
        {
            const string marker = "glance-clipboard-regression-keep-me";
            Assert.True(SelectionClipboard.TryRestoreUnicodeText(marker), "setup: could not set clipboard");
            Assert.Equal(marker, SelectionClipboard.SnapshotUnicodeText());

            var previous = SelectionClipboard.SnapshotUnicodeText();
            var stolen = SelectionClipboard.WaitForChangedUnicodeText(previous, attempts: 3, sleepMs: 5, out var seq);
            Assert.Null(stolen);
            Assert.False(SelectionClipboard.ShouldRestoreAfterSteal(stolen, seq));
            Assert.Equal(marker, SelectionClipboard.SnapshotUnicodeText());
        });
    }

    [SkippableFact]
    public void Restore_roundtrip_keeps_unicode_text()
    {
        Skip.If(!ProbeClipboardWritable(), "clipboard locked by another process (e.g. GameViewer)");

        RunSta(() =>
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

    private static bool ProbeClipboardWritable()
    {
        var ok = false;
        RunSta(() => ok = SelectionClipboard.TryRestoreUnicodeText("glance-clipboard-probe-" + Guid.NewGuid().ToString("N")));
        return ok;
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(20));
        if (thread.IsAlive) throw new TimeoutException("STA clipboard test timed out");
        if (error is not null) throw error;
    }
}
