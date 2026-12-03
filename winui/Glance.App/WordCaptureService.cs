using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Glance.Core;

namespace Glance.App;

/// <summary>
/// Global select-to-lookup, aligned with 有道划词:
/// mouse-up after drag/double-click → UIA → WM_COPY → Ctrl+C (clipboard restored) → OCR.
/// Ctrl+C is how Youdao works "everywhere"; we only skip known terminals (SIGINT).
/// </summary>
internal sealed class WordCaptureService : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmCopy = 0x0301;
    private const int WmQuit = 0x0012;
    private const int WmAppCapture = 0x8001; // WM_APP+1 — dispatch capture off the LL-hook thread
    private const int WmAppSyncKbHook = 0x8002; // install/remove keyboard hook for DoubleCtrl
    private const int GaRoot = 2;
    // Slightly above click-jitter so long-press without a real drag does not fire capture.
    private const int MinDragPx = 12;
    private const int MinOcrDragPx = 20;
    // Match YoudaoDictClient limits so we don't popup then show「未找到释义」.
    private const int MaxChars = 40;
    private const int FireCooldownMs = 120;
    private const int DoubleClickSlopPx = 6;
    private const int WhKeyboardLl = 13;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyUp = 0x0105;
    private const int VkControl = 0x11;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int DoubleCtrlGapMs = 420;
    private const int ArmedTtlMs = 8000;

    /// <summary>
    /// Processes where Ctrl+C is SIGINT / interrupt — never synthesize keys.
    /// Editors (Cursor/Code/…) stay allowed: same as Youdao, Ctrl+C = copy.
    /// </summary>
    private static readonly HashSet<string> CtrlCUnsafeTerminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "windowsterminal", "wt", "openconsole", "conhost",
        "termark", "hyper", "alacritty", "wezterm", "wezterm-gui",
        "mintty", "conemu", "conemu64", "tabby", "warp", "war.exe",
        "kitty", "putty", "securecrt", "xshell", "mobaxterm",
        "fluent-terminal", "terminus", "electerm",
    };

    private static readonly Regex WordLike = new(
        @"^[\p{L}\p{M}\p{N}'’.\-]+(?:\s+[\p{L}\p{M}\p{N}'’.\-]+){0,2}$",
        RegexOptions.Compiled);

    private readonly object _gate = new();
    private IntPtr _hook;
    private IntPtr _kbHook;
    private HookProc? _proc;
    private HookProc? _kbProc;
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _enabled;
    private volatile bool _stop;
    private volatile WordCaptureMode _mode = WordCaptureMode.Icon;
    private int _downX, _downY;
    private int _dragX0, _dragY0;
    private bool _down;
    private bool _armedDoubleClick;
    private long _lastClickMs;
    private int _lastClickX, _lastClickY;
    private long _lastFireMs;
    private int _captureSeq;
    private int _captureBusy;
    private long _lastCtrlUpMs;
    private string? _armedText;
    private int _armedX, _armedY;
    private long _armedAtMs;

    public event Action<string, int, int>? SelectionCaptured;

    /// <summary>Any left-button down while capture is enabled (for dismissing the popup).</summary>
    public event Action<int, int>? PointerDown;

    /// <summary>
    /// Fallback when clipboard/UIA cannot read selection (terminals).
    /// Args: drag start/end screen coords → OCR text or null.
    /// </summary>
    public Func<int, int, int, int, Task<string?>>? TryOcrRegionAsync { get; set; }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (enabled) EnsureStarted();
        else Stop();
    }

    private void EnsureStarted()
    {
        lock (_gate)
        {
            if (_hook != IntPtr.Zero) return;
            _stop = false;
            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "glance-word-capture",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    private void Stop()
    {
        _stop = true;
        _enabled = false;
        _down = false;
        ClearArmed();
        uint tid = 0;
        lock (_gate) tid = _threadId;
        if (tid != 0)
            PostThreadMessage((int)tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
        try { _thread?.Join(1500); } catch { /* ignore */ }
        lock (_gate)
        {
            _thread = null;
            _hook = IntPtr.Zero;
            _kbHook = IntPtr.Zero;
            _threadId = 0;
        }
    }

    public void Dispose() => Stop();

    private void ThreadMain()
    {
        _threadId = GetCurrentThreadId();
        _proc = HookCallback;
        _kbProc = KeyboardHookCallback;
        _hook = SetWindowsHookEx(WhMouseLl, _proc, GetModuleHandle(null), 0);
        // Keyboard hook only when needed — keeps Ctrl+C path clear in Icon/Auto modes.
        if (_mode == WordCaptureMode.DoubleCtrl)
            _kbHook = SetWindowsHookEx(WhKeyboardLl, _kbProc, GetModuleHandle(null), 0);
        try
        {
            while (!_stop && GetMessage(out var msg, IntPtr.Zero, 0, 0))
            {
                if (msg.message == WmQuit) break;
                if (msg.message == WmAppSyncKbHook)
                {
                    SyncKeyboardHook();
                    continue;
                }
                if (msg.message == WmAppCapture)
                {
                    // Never run capture (Sleep/clipboard) on the LL-hook thread —
                    // that stalls every mouse event system-wide.
                    var x = unchecked((int)msg.wParam.ToInt64());
                    var y = unchecked((int)msg.lParam.ToInt64());
                    var dragX0 = _dragX0;
                    var dragY0 = _dragY0;
                    if (Interlocked.CompareExchange(ref _captureBusy, 1, 0) != 0)
                        continue;
                    var worker = new Thread(() =>
                    {
                        try { TryCapture(x, y, dragX0, dragY0); }
                        finally { Interlocked.Exchange(ref _captureBusy, 0); }
                    })
                    {
                        IsBackground = true,
                        Name = "glance-word-capture-work",
                    };
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Start();
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (_kbHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_kbHook);
                _kbHook = IntPtr.Zero;
            }
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _threadId = 0;
        }
    }

    public void SetMode(WordCaptureMode mode)
    {
        _mode = mode;
        uint tid;
        lock (_gate) tid = _threadId;
        if (tid != 0)
            PostThreadMessage(unchecked((int)tid), WmAppSyncKbHook, IntPtr.Zero, IntPtr.Zero);
    }

    private void SyncKeyboardHook()
    {
        if (_mode == WordCaptureMode.DoubleCtrl)
        {
            if (_kbHook == IntPtr.Zero && _kbProc is not null)
                _kbHook = SetWindowsHookEx(WhKeyboardLl, _kbProc, GetModuleHandle(null), 0);
        }
        else if (_kbHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_kbHook);
            _kbHook = IntPtr.Zero;
        }
    }

    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _enabled && _mode == WordCaptureMode.DoubleCtrl)
        {
            var msg = wParam.ToInt32();
            if (msg is WmKeyUp or WmSysKeyUp)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if (info.VkCode is VkControl or VkLControl or VkRControl)
                    OnCtrlUp();
            }
        }
        return CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    private void OnCtrlUp()
    {
        var now = Environment.TickCount64;
        var gap = now - _lastCtrlUpMs;
        _lastCtrlUpMs = now;
        if (gap is <= 0 or > DoubleCtrlGapMs) return;

        string? text;
        int x, y;
        lock (_gate)
        {
            if (_armedText is null || now - _armedAtMs > ArmedTtlMs) return;
            text = _armedText;
            x = _armedX;
            y = _armedY;
            _armedText = null;
        }
        if (text is null) return;
        SelectionCaptured?.Invoke(text, x, y);
    }

    private void ClearArmed()
    {
        lock (_gate) _armedText = null;
    }

    private void ArmForDoubleCtrl(string text, int screenX, int screenY)
    {
        lock (_gate)
        {
            _armedText = text;
            _armedX = screenX;
            _armedY = screenY;
            _armedAtMs = Environment.TickCount64;
        }
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _enabled)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            if (msg == WmLButtonDown)
            {
                _down = true;
                _downX = info.pt.X;
                _downY = info.pt.Y;
                var nowClick = Environment.TickCount64;
                var dblMs = GetDoubleClickTime();
                _armedDoubleClick = nowClick - _lastClickMs <= dblMs
                                    && Math.Abs(info.pt.X - _lastClickX) <= DoubleClickSlopPx
                                    && Math.Abs(info.pt.Y - _lastClickY) <= DoubleClickSlopPx;
                _lastClickMs = nowClick;
                _lastClickX = info.pt.X;
                _lastClickY = info.pt.Y;
                // Invalidate in-flight OCR so a late result cannot reopen a dismissed popup.
                Interlocked.Increment(ref _captureSeq);
                // New click cancels a waiting「双击 Ctrl」arm (有道同理).
                ClearArmed();
                try { PointerDown?.Invoke(info.pt.X, info.pt.Y); } catch { /* ignore */ }
            }
            else if (msg == WmLButtonUp && _down)
            {
                _down = false;
                var dx = Math.Abs(info.pt.X - _downX);
                var dy = Math.Abs(info.pt.Y - _downY);
                // 有道：拖选或双击选中单词后松手即取词。
                if (_armedDoubleClick || dx >= MinDragPx || dy >= MinDragPx)
                {
                    _dragX0 = _downX;
                    _dragY0 = _downY;
                    // Post only — capture (Sleep/clipboard/UIA) runs on a worker STA, never here.
                    PostThreadMessage(
                        unchecked((int)_threadId), WmAppCapture, (IntPtr)info.pt.X, (IntPtr)info.pt.Y);
                }
                _armedDoubleClick = false;
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private void TryCapture(int screenX, int screenY, int dragX0, int dragY0)
    {
        var now = Environment.TickCount64;
        if (now - _lastFireMs < FireCooldownMs) return;
        _lastFireMs = now;

        try
        {
            var fg = GetForegroundWindow();
            var atPoint = WindowFromPoint(new Point { X = screenX, Y = screenY });
            var rootAtPoint = atPoint != IntPtr.Zero ? GetAncestor(atPoint, GaRoot) : IntPtr.Zero;
            foreach (var hwnd in new[] { fg, rootAtPoint, atPoint })
            {
                if (hwnd == IntPtr.Zero) continue;
                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == (uint)Environment.ProcessId)
                    return;
            }

            // Prefer UIA — never touch the clipboard when selection is readable.
            var allowCtrlC = CanUseCtrlC(fg, rootAtPoint);
            string? text = UiaSelectionReader.TryRead(screenX, screenY);

            if (string.IsNullOrWhiteSpace(text))
                text = TryCopyViaWmCopy(atPoint);

            if (string.IsNullOrWhiteSpace(text) && allowCtrlC)
                text = StealSelectionText();

            if (!string.IsNullOrWhiteSpace(text))
            {
                FireIfValid(text, screenX, screenY);
                return;
            }

            // Terminals / non-selectable hosts: OCR the drag band.
            if (TryOcrRegionAsync is null) return;
            if (Math.Abs(screenX - dragX0) < MinOcrDragPx && Math.Abs(screenY - dragY0) < MinOcrDragPx)
                return;
            var seq = Interlocked.Increment(ref _captureSeq);
            var x0 = dragX0;
            var y0 = dragY0;
            var x1 = screenX;
            var y1 = screenY;
            _ = Task.Run(async () =>
            {
                try
                {
                    var ocr = await TryOcrRegionAsync(x0, y0, x1, y1).ConfigureAwait(false);
                    if (seq != Volatile.Read(ref _captureSeq)) return;
                    if (string.IsNullOrWhiteSpace(ocr)) return;
                    FireIfValid(ocr, x1, y1);
                }
                catch
                {
                    // Ignore OCR failures.
                }
            });
        }
        catch
        {
            // Ignore capture failures.
        }
    }

    private void FireIfValid(string text, int screenX, int screenY)
    {
        text = Normalize(text);
        if (text.Length is 0 or > MaxChars) return;
        // OCR may return a short phrase — take the first token if the whole line fails WordLike.
        if (!WordLike.IsMatch(text) && !LooksChinese(text))
        {
            var token = text.Split([' ', '\t', '|', '｜', '·'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (token is null) return;
            text = token.Trim();
            if (text.Length is 0 or > MaxChars) return;
            if (!WordLike.IsMatch(text) && !LooksChinese(text)) return;
        }

        if (_mode == WordCaptureMode.DoubleCtrl)
        {
            ArmForDoubleCtrl(text, screenX, screenY);
            return;
        }

        SelectionCaptured?.Invoke(text, screenX, screenY);
    }

    private static string Normalize(string text)
    {
        text = text.Trim().Replace("\r\n", " ").Replace('\n', ' ').Replace('\t', ' ');
        while (text.Contains("  ", StringComparison.Ordinal))
            text = text.Replace("  ", " ", StringComparison.Ordinal);
        return text;
    }

    private static bool LooksChinese(string text) => TextScript.LooksChinese(text);

    /// <summary>
    /// Youdao-style: Ctrl+C almost everywhere. Skip only consoles / terminal apps (SIGINT).
    /// </summary>
    private static bool CanUseCtrlC(IntPtr fg, IntPtr rootAtPoint)
    {
        foreach (var hwnd in new[] { fg, rootAtPoint })
        {
            if (hwnd == IntPtr.Zero) continue;
            if (IsTerminalWindowClass(hwnd)) return false;
            if (IsUnsafeTerminalProcess(hwnd)) return false;
        }
        return true;
    }

    private static bool IsUnsafeTerminalProcess(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return CtrlCUnsafeTerminals.Contains(proc.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTerminalWindowClass(IntPtr hwnd)
    {
        var cls = new StringBuilder(256);
        if (GetClassName(hwnd, cls, cls.Capacity) <= 0) return false;
        var name = cls.ToString();
        return name.Equals("ConsoleWindowClass", StringComparison.OrdinalIgnoreCase)
               || name.Equals("CASCADIA_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase)
               || name.Contains("Console", StringComparison.OrdinalIgnoreCase)
               || name.Contains("Terminal", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("ConEmu", StringComparison.OrdinalIgnoreCase)
               || name.Equals("mintty", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ask the control under the cursor to copy selection via WM_COPY — does not
    /// synthesize Ctrl+C, so consoles / IDE terminals are never interrupted.
    /// </summary>
    private static string? TryCopyViaWmCopy(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        // Probe must never wipe the board first (see SelectionClipboard policy).
        var previous = SelectionClipboard.SnapshotUnicodeText();
        string? stolen = null;
        uint seqWhenStolen = 0;
        try
        {
            for (var hop = 0; hop < 3 && hwnd != IntPtr.Zero; hop++)
            {
                SendMessage(hwnd, WmCopy, IntPtr.Zero, IntPtr.Zero);
                stolen = SelectionClipboard.WaitForChangedUnicodeText(previous, attempts: 4, sleepMs: 8, out seqWhenStolen);
                if (stolen is not null) return stolen;
                hwnd = GetParent(hwnd);
            }

            return null;
        }
        finally
        {
            if (SelectionClipboard.ShouldRestoreAfterSteal(stolen, seqWhenStolen))
                SelectionClipboard.TryRestoreUnicodeText(previous);
        }
    }

    private static string? StealSelectionText()
    {
        var previous = SelectionClipboard.SnapshotUnicodeText();
        // Never wipe the clipboard before Ctrl+C — if the host ignores copy, wiping leaves paste broken.

        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x43, 0, 0, UIntPtr.Zero);
        keybd_event(0x43, 0, 2, UIntPtr.Zero);
        keybd_event(0x11, 0, 2, UIntPtr.Zero);

        string? stolen = null;
        uint seqWhenStolen = 0;
        try
        {
            stolen = SelectionClipboard.WaitForChangedUnicodeText(previous, attempts: 12, sleepMs: 8, out seqWhenStolen);
            return stolen;
        }
        finally
        {
            // Skip restore if the user copied something else while we were probing.
            if (SelectionClipboard.ShouldRestoreAfterSteal(stolen, seqWhenStolen))
                SelectionClipboard.TryRestoreUnicodeText(previous);
        }
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point pt;
        public int mouseData;
        public int flags;
        public int time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public int VkCode;
        public int ScanCode;
        public int Flags;
        public int Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Point pt;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(int idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point pt);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
