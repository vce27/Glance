using System.Runtime.InteropServices;

namespace Glance.App;

/// <summary>Swallow Left/Right Windows key via WH_KEYBOARD_LL (blocks Start menu / Win+* chords).</summary>
internal sealed class WinKeyBlockService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly LowLevelHookThread _pump = new("glance-win-block");
    private readonly object _gate = new();
    private IntPtr _hook;
    private HookProc? _proc;
    private volatile bool _enabled;

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (enabled) EnsureStarted();
        else _pump.Stop();
    }

    private void EnsureStarted()
    {
        if (_pump.IsRunning) return;
        _pump.Start(
            onStart: () =>
            {
                _proc = HookCallback;
                lock (_gate)
                    _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
            },
            onStop: () =>
            {
                lock (_gate)
                {
                    if (_hook != IntPtr.Zero)
                    {
                        UnhookWindowsHookEx(_hook);
                        _hook = IntPtr.Zero;
                    }
                }
            });
    }

    public void Dispose()
    {
        _enabled = false;
        _pump.Dispose();
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _enabled)
        {
            var msg = unchecked((int)wParam.ToInt64());
            if (msg is WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if (info.vkCode is VkLWin or VkRWin)
                    return (IntPtr)1;
            }
        }
        IntPtr hook;
        lock (_gate) hook = _hook;
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
