using System.Runtime.InteropServices;

namespace Glance.App;

/// <summary>Minimal Win32 tray icon for unpackaged WinUI.</summary>
internal sealed class TrayIconHost : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly HiddenMessageHwnd.WndProc _proc;
    private readonly Action _show;
    private readonly Action _quit;
    private readonly Action _capture;
    private readonly IntPtr _icon;
    private readonly uint _taskbarCreated;
    private bool _added;
    private bool _disposed;
    private const nuint RetryTimer = 1;
    private const uint WmTimer = 0x0113;
    public bool IsAvailable => _added;
    private const uint WmTray = 0x8001;
    private const uint WmCommand = 0x0111;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint NimAdd = 0x00000000;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NimModify = 0x00000001;
    private const uint NiifInfo = 0x00000001;
    private const int IdShow = 1001;
    private const int IdCapture = 1002;
    private const int IdQuit = 1003;

    public TrayIconHost(Action show, Action quit, Action capture)
    {
        _show = show;
        _quit = quit;
        _capture = capture;
        _proc = WndProcImpl;
        // A message-only HWND cannot receive the Explorer TaskbarCreated broadcast.
        _hwnd = HiddenMessageHwnd.Create("GlanceTrayHidden", _proc, messageOnly: false);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        _icon = AppIconLoader.LoadTrayIconHandle();
        TryEnsureAdded();
    }

    public bool TryEnsureAdded()
    {
        if (_disposed) return false;
        if (_added) return true;
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTray,
            hIcon = _icon,
            szTip = "Glance",
        };
        _added = Shell_NotifyIcon(NimAdd, ref data);
        if (_added)
            KillTimer(_hwnd, RetryTimer);
        else
            SetTimer(_hwnd, RetryTimer, 5000, IntPtr.Zero);
        return _added;
    }

    /// <summary>弹一条托盘气泡通知（用于划词超长等需要告知用户却不打断操作的情况）。</summary>
    public void ShowBalloon(string title, string text)
    {
        if (_disposed || !_added) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifInfo,
            szInfo = text,
            szInfoTitle = title,
            dwInfoFlags = NiifInfo,
        };
        Shell_NotifyIcon(NimModify, ref data);
    }

    private IntPtr WndProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_taskbarCreated != 0 && msg == _taskbarCreated)
        {
            _added = false;
            if (!TryEnsureAdded()) _show();
        }
        else if (msg == WmTimer && (nuint)wParam == RetryTimer)
            TryEnsureAdded();
        else if (msg == WmTray)
        {
            var mouse = (uint)lParam.ToInt64() & 0xFFFF;
            if (mouse == WmLButtonUp)
                _show();
            else if (mouse == WmRButtonUp)
                ShowMenu();
        }
        else if (msg == WmCommand)
        {
            var id = wParam.ToInt32() & 0xFFFF;
            if (id == IdShow) _show();
            else if (id == IdCapture) _capture();
            else if (id == IdQuit) _quit();
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, IdShow, "显示窗口");
        AppendMenu(menu, 0, IdCapture, "截屏翻译");
        AppendMenu(menu, 0x800, 0, ""); // MF_SEPARATOR
        AppendMenu(menu, 0, IdQuit, "退出");
        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd);
        TrackPopupMenu(menu, 0, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
        DestroyMenu(menu);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        KillTimer(_hwnd, RetryTimer);
        if (_added)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
            };
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero)
            AppIconLoader.DestroyIcon(_icon);
        DestroyWindow(_hwnd);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern nuint SetTimer(IntPtr hwnd, nuint id, uint interval, IntPtr callback);
    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hwnd, nuint id);
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
