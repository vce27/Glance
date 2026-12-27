using System.Runtime.InteropServices;

namespace Glance.App;

/// <summary>Shared HWND_MESSAGE window registration for tray / hotkeys.</summary>
internal static class HiddenMessageHwnd
{
    public const int HwndMessage = -3;
    private const int ErrorClassAlreadyExists = 1410;

    public static IntPtr Create(string className, WndProc proc, bool messageOnly = true)
    {
        var wc = new WndClass
        {
            LpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
            HInstance = GetModuleHandle(null),
            LpszClassName = className,
        };
        var atom = RegisterClass(ref wc);
        if (atom == 0)
        {
            var err = Marshal.GetLastWin32Error();
            if (err != ErrorClassAlreadyExists)
                throw new InvalidOperationException("RegisterClass failed: " + err);
        }

        var hwnd = CreateWindowEx(
            0, className, "", 0,
            0, 0, 0, 0,
            messageOnly ? new IntPtr(HwndMessage) : IntPtr.Zero, IntPtr.Zero, wc.HInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
        return hwnd;
    }

    public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint Style;
        public IntPtr LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public IntPtr HInstance;
        public IntPtr HIcon;
        public IntPtr HCursor;
        public IntPtr HbrBackground;
        public string LpszMenuName;
        public string LpszClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WndClass lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
