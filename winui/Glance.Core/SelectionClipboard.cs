using System.Runtime.InteropServices;
using System.Text;

namespace Glance.Core;

/// <summary>
/// Clipboard helpers for划词. Hard rules:
/// 1) Never EmptyClipboard before a probe — a failed copy must not wipe the user's paste buffer.
/// 2) Restore previous text only when we actually replaced the clipboard AND the sequence
///    number is unchanged (user did not copy something else mid-flight).
/// 3) Never steal when the board holds non-text content we cannot restore (images/files).
/// </summary>
public static class SelectionClipboard
{
    public static bool ShouldRestoreAfterSteal(string? stolen, uint sequenceWhenStolen)
    {
        if (stolen is null) return false;
        return GetClipboardSequenceNumber() == sequenceWhenStolen;
    }

    /// <summary>
    /// Safe to send WM_COPY / Ctrl+C only when we can restore afterward:
    /// unicode text was readable, or the clipboard was empty.
    /// </summary>
    public static bool CanSafelyProbeCopy(string? unicodeSnapshot)
    {
        if (unicodeSnapshot is not null) return true;
        if (!TryOpenClipboard()) return false;
        try { return CountClipboardFormats() == 0; }
        finally { CloseClipboard(); }
    }

    public static uint SequenceNumber() => GetClipboardSequenceNumber();

    public static string? SnapshotUnicodeText()
    {
        if (!TryOpenClipboard()) return null;
        try { return ReadUnicodeUnlocked(); }
        finally { CloseClipboard(); }
    }

    /// <summary>
    /// Write unicode text. Used only to restore a snapshot we took earlier.
    /// Retries briefly so a transient OpenClipboard failure does not leave an empty board
    /// after a successful steal.
    /// </summary>
    public static bool TryRestoreUnicodeText(string? previous)
    {
        if (previous is null) return false;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var bytes = Encoding.Unicode.GetBytes(previous + "\0");
            var h = GlobalAlloc(0x0002 /*GMEM_MOVEABLE*/, (UIntPtr)bytes.Length);
            if (h == IntPtr.Zero) return false;
            var p = GlobalLock(h);
            if (p == IntPtr.Zero)
            {
                GlobalFree(h);
                return false;
            }
            Marshal.Copy(bytes, 0, p, bytes.Length);
            GlobalUnlock(h);

            if (!TryOpenClipboard())
            {
                GlobalFree(h);
                Thread.Sleep(15);
                continue;
            }

            try
            {
                // Restore-only empty: probe paths must never reach here without a prior successful steal.
                EmptyClipboard();
                if (SetClipboardData(13 /*CF_UNICODETEXT*/, h) == IntPtr.Zero)
                {
                    GlobalFree(h);
                    Thread.Sleep(15);
                    continue;
                }
                return true;
            }
            finally { CloseClipboard(); }
        }

        return false;
    }

    /// <summary>
    /// Poll until clipboard unicode text differs from <paramref name="previous"/> or attempts run out.
    /// Does not empty or write the clipboard.
    /// </summary>
    public static string? WaitForChangedUnicodeText(string? previous, int attempts, int sleepMs, out uint sequenceWhenRead)
    {
        sequenceWhenRead = 0;
        for (var i = 0; i < attempts; i++)
        {
            Thread.Sleep(sleepMs);
            if (!TryOpenClipboard()) continue;
            try
            {
                var text = ReadUnicodeUnlocked();
                if (!string.IsNullOrEmpty(text) && text != previous)
                {
                    sequenceWhenRead = GetClipboardSequenceNumber();
                    return text;
                }
            }
            finally { CloseClipboard(); }
        }
        return null;
    }

    private static bool TryOpenClipboard()
    {
        for (var i = 0; i < 10; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    private static string? ReadUnicodeUnlocked()
    {
        var h = GetClipboardData(13);
        if (h == IntPtr.Zero) return null;
        var p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { GlobalUnlock(h); }
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern int CountClipboardFormats();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
