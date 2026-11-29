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
    private const int WmQuit = 0x0012;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly object _gate = new();
    private IntPtr _hook;
    private HookProc? _proc;
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _enabled;
    private volatile bool _stop;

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
                Name = "glance-win-block",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    private void Stop()
    {
        _stop = true;
        _enabled = false;
        uint tid = 0;
        lock (_gate) tid = _threadId;
        if (tid != 0)
            PostThreadMessage((int)tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
        try { _thread?.Join(1500); } catch { /* ignore */ }
        lock (_gate)
        {
            _thread = null;
            _hook = IntPtr.Zero;
            _threadId = 0;
        }
    }

    public void Dispose() => Stop();

    private void ThreadMain()
    {
        _threadId = GetCurrentThreadId();
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        try
        {
            while (!_stop && GetMessage(out var msg, IntPtr.Zero, 0, 0))
            {
                if (msg.message == WmQuit) break;
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _threadId = 0;
        }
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
        return CallNextHookEx(_hook, code, wParam, lParam);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(int idThread, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
