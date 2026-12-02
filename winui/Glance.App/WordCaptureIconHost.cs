using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Glance.App;

/// <summary>
/// Tiny划词 chip: layered Win32 popup (no WinUI chrome).
/// </summary>
internal sealed class WordCaptureIconHost : IDisposable
{
    // Logical DIP; physical size = Dip * dpi/96 per monitor.
    private const int ChipDip = 30;
    private const int HoldMs = 3200;
    private const int FadeMs = 1600;
    private const int HoverOpenDelayMs = 140;
    private const string ClassName = "Glance.WordCaptureIcon.v7";

    private static readonly object ClassGate = new();
    private static readonly Dictionary<nint, WordCaptureIconHost> Hosts = new();
    private static readonly WndProcThunk ClassThunk = ClassWndProc;
    private static bool _classRegistered;

    private readonly DispatcherQueueTimer _fadeTimer;
    private readonly DispatcherQueueTimer _hoverOpenTimer;
    private readonly WndProcThunk _wndThunk;
    private nint _hwnd;
    private string _pendingText = "";
    private int _anchorX, _anchorY;
    private int _chipPx = ChipDip;
    private long _shownAtMs;
    private bool _hovering;
    private bool _disposed;
    private byte _alpha = 255;
    private Action<string, int, int>? _openLookup;
    private Action<string>? _prefetch;
    private Bitmap? _master; // high-res asset; scaled per DPI at paint time

    private delegate nint WndProcThunk(nint hWnd, uint msg, nint wParam, nint lParam);

    public WordCaptureIconHost(DispatcherQueue dispatcherQueue)
    {
        EnsureWindowClass();
        _wndThunk = InstanceWndProc;
        _master = LoadMasterChipBitmap();

        _hwnd = CreateWindowEx(
            WsExLayered | WsExTopmost | WsExToolWindow | WsExNoActivate,
            ClassName,
            "",
            WsPopup,
            0, 0, ChipDip, ChipDip,
            nint.Zero, nint.Zero, GetModuleHandle(null), nint.Zero);
        if (_hwnd == nint.Zero)
            throw new InvalidOperationException("CreateWindowEx failed for word-capture icon");

        Hosts[_hwnd] = this;
        SetWindowLongPtr(_hwnd, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_wndThunk));

        _fadeTimer = dispatcherQueue.CreateTimer();
        _fadeTimer.Interval = TimeSpan.FromMilliseconds(33);
        _fadeTimer.IsRepeating = true;
        _fadeTimer.Tick += (_, _) => OnFadeTick();

        // Slight delay so merely crossing the chip doesn't pop the dict.
        _hoverOpenTimer = dispatcherQueue.CreateTimer();
        _hoverOpenTimer.Interval = TimeSpan.FromMilliseconds(HoverOpenDelayMs);
        _hoverOpenTimer.IsRepeating = false;
        _hoverOpenTimer.Tick += (_, _) =>
        {
            if (_hovering && IsShowing) OpenLookup();
        };
    }

    public bool IsShowing => _hwnd != nint.Zero && IsWindowVisible(_hwnd);

    public void ShowFor(
        string text, int screenX, int screenY,
        Action<string, int, int> openLookup,
        Action<string>? prefetch = null)
    {
        if (_disposed || _hwnd == nint.Zero) return;
        _pendingText = text.Trim();
        _openLookup = openLookup;
        _prefetch = prefetch;
        _hovering = false;
        _alpha = 255;
        if (_pendingText.Length == 0) return;

        _anchorX = screenX;
        _anchorY = screenY;
        var dpi = DpiForPoint(screenX, screenY);
        _chipPx = Math.Max(28, (int)Math.Round(ChipDip * dpi / 96.0));
        // Sit just past the selection end — never cover the highlighted glyphs.
        var padX = (int)Math.Round(22 * dpi / 96.0);
        var padY = (int)Math.Round(10 * dpi / 96.0);
        var x = screenX + padX;
        var y = screenY + padY;
        ClampToWorkArea(ref x, ref y, _chipPx, _chipPx, screenX, screenY, dpi);

        _shownAtMs = Environment.TickCount64;
        SetWindowPos(_hwnd, HwndTopMost, x, y, _chipPx, _chipPx, SwpNoActivate | SwpNoCopyBits);
        if (!PaintLayered(_alpha)) return;
        SetWindowPos(_hwnd, HwndTopMost, x, y, _chipPx, _chipPx,
            SwpShowWindow | SwpNoActivate | SwpNoCopyBits);
        _fadeTimer.Stop();
        _fadeTimer.Start();

        // Prefetch as soon as the chip appears so hover-open is nearly instant.
        try { _prefetch?.Invoke(_pendingText); } catch { /* ignore */ }
    }

    public void DismissIfOutside(int screenX, int screenY)
    {
        if (!IsShowing) return;
        if (Environment.TickCount64 - _shownAtMs < 280
            && Math.Abs(screenX - _anchorX) < 40
            && Math.Abs(screenY - _anchorY) < 40)
            return;

        GetWindowRect(_hwnd, out var rc);
        if (screenX >= rc.Left && screenX < rc.Right && screenY >= rc.Top && screenY < rc.Bottom)
            return;

        HideQuiet();
    }

    public void HideQuiet()
    {
        _fadeTimer.Stop();
        _hoverOpenTimer.Stop();
        _hovering = false;
        _openLookup = null;
        _prefetch = null;
        _alpha = 255;
        if (_hwnd != nint.Zero)
            ShowWindow(_hwnd, SwHide);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        HideQuiet();
        _master?.Dispose();
        _master = null;
        if (_hwnd != nint.Zero)
        {
            Hosts.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }
    }

    private void OnFadeTick()
    {
        if (!IsShowing) { _fadeTimer.Stop(); return; }
        if (_hovering)
        {
            if (_alpha != 255) { _alpha = 255; PaintLayered(_alpha); }
            return;
        }

        var elapsed = Environment.TickCount64 - _shownAtMs;
        if (elapsed < HoldMs)
        {
            if (_alpha != 255) { _alpha = 255; PaintLayered(_alpha); }
            return;
        }

        var t = (elapsed - HoldMs) / (double)FadeMs;
        if (t >= 1) { HideQuiet(); return; }

        var next = (byte)Math.Clamp((int)Math.Round(255 * (1 - t * t)), 0, 255);
        if (next == _alpha) return;
        _alpha = next;
        PaintLayered(_alpha);
    }

    private void OpenLookup()
    {
        var text = _pendingText;
        var x = _anchorX;
        var y = _anchorY;
        var open = _openLookup;
        HideQuiet();
        if (open is null || text.Length == 0) return;
        open(text, x, y);
    }

    private nint InstanceWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmMouseMove:
                if (!_hovering)
                {
                    _hovering = true;
                    var tme = new TrackMouseEventStruct
                    {
                        CbSize = Marshal.SizeOf<TrackMouseEventStruct>(),
                        DwFlags = TmeLeave,
                        HwndTrack = hWnd,
                    };
                    TrackMouseEvent(ref tme);
                    _hoverOpenTimer.Stop();
                    _hoverOpenTimer.Start();
                }
                return 0;
            case WmMouseLeave:
                _hovering = false;
                _hoverOpenTimer.Stop();
                return 0;
            case WmLButtonUp:
                _hoverOpenTimer.Stop();
                OpenLookup();
                return 0;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static nint ClassWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
        => Hosts.TryGetValue(hWnd, out var host)
            ? host.InstanceWndProc(hWnd, msg, wParam, lParam)
            : DefWindowProc(hWnd, msg, wParam, lParam);

    private bool PaintLayered(byte alpha)
    {
        if (_hwnd == nint.Zero || _master is null) return false;

        using var scaled = new Bitmap(_chipPx, _chipPx, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(_master, 0, 0, _chipPx, _chipPx);
        }

        var screenDc = GetDC(nint.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBmp = CreatePremultipliedHBitmap(scaled);
        if (hBmp == nint.Zero)
        {
            DeleteDC(memDc);
            ReleaseDC(nint.Zero, screenDc);
            return false;
        }

        var old = SelectObject(memDc, hBmp);
        try
        {
            GetWindowRect(_hwnd, out var rc);
            var topPos = new PointNative { X = rc.Left, Y = rc.Top };
            var size = new SizeNative { Cx = _chipPx, Cy = _chipPx };
            var pointSource = new PointNative { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = alpha,
                AlphaFormat = AcSrcAlpha,
            };
            return UpdateLayeredWindow(_hwnd, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, UlwAlpha);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(nint.Zero, screenDc);
        }
    }

    private static nint CreatePremultipliedHBitmap(Bitmap src)
    {
        var w = src.Width;
        var h = src.Height;
        var bmi = new BitmapInfo
        {
            BmiHeader = new BitmapInfoHeader
            {
                BiSize = Marshal.SizeOf<BitmapInfoHeader>(),
                BiWidth = w,
                BiHeight = -h,
                BiPlanes = 1,
                BiBitCount = 32,
                BiCompression = BiRgb,
            },
        };

        var hdc = GetDC(nint.Zero);
        var hBmp = CreateDIBSection(hdc, ref bmi, DibRgbColors, out var bits, nint.Zero, 0);
        ReleaseDC(nint.Zero, hdc);
        if (hBmp == nint.Zero || bits == nint.Zero) return nint.Zero;

        var rect = new Rectangle(0, 0, w, h);
        var data = src.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var srcBytes = new byte[Math.Abs(data.Stride) * h];
            Marshal.Copy(data.Scan0, srcBytes, 0, srcBytes.Length);
            var dstBytes = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                var sRow = y * data.Stride;
                var dRow = y * w * 4;
                for (var x = 0; x < w; x++)
                {
                    var si = sRow + x * 4;
                    var di = dRow + x * 4;
                    var b = srcBytes[si + 0];
                    var g = srcBytes[si + 1];
                    var r = srcBytes[si + 2];
                    var a = srcBytes[si + 3];
                    dstBytes[di + 0] = (byte)(b * a / 255);
                    dstBytes[di + 1] = (byte)(g * a / 255);
                    dstBytes[di + 2] = (byte)(r * a / 255);
                    dstBytes[di + 3] = a;
                }
            }
            Marshal.Copy(dstBytes, 0, bits, dstBytes.Length);
        }
        finally
        {
            src.UnlockBits(data);
        }

        return hBmp;
    }

    /// <summary>White squircle + Glance-blue "A" (128px master, scaled per-monitor DPI).</summary>
    private static Bitmap LoadMasterChipBitmap()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "word-capture-chip.png");
            if (File.Exists(path))
            {
                using var src = Image.FromFile(path);
                return new Bitmap(src);
            }
        }
        catch { /* fall through */ }

        const int fallback = 128;
        var bmp = new Bitmap(fallback, fallback, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.Clear(Color.Transparent);
        var pad = fallback * 0.12f;
        var rr = fallback * 0.28f;
        using (var path = RoundedRect(pad, pad, fallback - pad * 2, fallback - pad * 2, rr))
        using (var brush = new SolidBrush(Color.White))
            g.FillPath(brush, path);
        using var font = new Font("Segoe UI Semibold", fallback * 0.46f, FontStyle.Bold, GraphicsUnit.Pixel);
        var sz = g.MeasureString("A", font);
        using var blue = new SolidBrush(Color.FromArgb(255, 0, 120, 212));
        g.DrawString("A", font, blue, (fallback - sz.Width) / 2f, (fallback - sz.Height) / 2f - 1f);
        return bmp;
    }

    private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        r = Math.Min(r, Math.Min(w, h) / 2f);
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static uint DpiForPoint(int x, int y)
    {
        var monitor = MonitorFromPoint(new PointNative { X = x, Y = y }, MonitorDefaultToNearest);
        if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0)
            return dpiX;
        return 96;
    }

    private static void ClampToWorkArea(ref int x, ref int y, int w, int h, int nearX, int nearY, uint dpi)
    {
        var monitor = MonitorFromPoint(new PointNative { X = nearX, Y = nearY }, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var r = info.Work;
        var pad = (int)Math.Round(12 * dpi / 96.0);
        if (x + w > r.Right) x = nearX - w - pad;
        if (y + h > r.Bottom) y = nearY - h - pad;
        x = Math.Max(r.Left, Math.Min(x, r.Right - w));
        y = Math.Max(r.Top, Math.Min(y, r.Bottom - h));
    }

    private static void EnsureWindowClass()
    {
        lock (ClassGate)
        {
            if (_classRegistered) return;
            var wndClass = new WndClassEx
            {
                CbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                LpfnWndProc = Marshal.GetFunctionPointerForDelegate(ClassThunk),
                HInstance = GetModuleHandle(null),
                LpszClassName = ClassName,
                HCursor = LoadCursor(nint.Zero, IdcHand),
            };
            var atom = RegisterClassEx(ref wndClass);
            if (atom == 0)
            {
                var err = Marshal.GetLastWin32Error();
                if (err != 1410)
                    throw new InvalidOperationException("RegisterClassEx failed: " + err);
            }
            _classRegistered = true;
        }
    }

    #region Win32

    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmMouseLeave = 0x02A3;
    private const int GwlpWndProc = -4;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoCopyBits = 0x0100;
    private const int SwHide = 0;
    private const nint HwndTopMost = -1;
    private const byte AcSrcOver = 0;
    private const byte AcSrcAlpha = 1;
    private const uint UlwAlpha = 0x00000002;
    private const uint TmeLeave = 0x00000002;
    private const nint IdcHand = 32649;
    private const uint MonitorDefaultToNearest = 2;
    private const int BiRgb = 0;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeNative { public int Cx; public int Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventStruct
    {
        public int CbSize;
        public uint DwFlags;
        public nint HwndTrack;
        public uint DwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint CbSize;
        public uint Style;
        public nint LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public nint HInstance;
        public nint HIcon;
        public nint HCursor;
        public nint HbrBackground;
        public string? LpszMenuName;
        public string LpszClassName;
        public nint HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectNative Monitor;
        public RectNative Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int BiSize, BiWidth, BiHeight;
        public short BiPlanes, BiBitCount;
        public int BiCompression, BiSizeImage, BiXPelsPerMeter, BiYPelsPerMeter, BiClrUsed, BiClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader BmiHeader;
        public int BmiColors;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx pc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RectNative lpRect);
    [DllImport("user32.dll")] private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TrackMouseEventStruct lpEventTrack);
    [DllImport("user32.dll")] private static extern nint LoadCursor(nint hInstance, nint lpCursorName);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(PointNative pt, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfo lpmi);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDc);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(
        nint hWnd, nint hdcDst, ref PointNative pptDst, ref SizeNative psize,
        nint hdcSrc, ref PointNative pptSrc, int crKey, ref BlendFunction pblend, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint hgdi);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint ho);
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, ref BitmapInfo pbmi, uint iUsage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    #endregion
}
