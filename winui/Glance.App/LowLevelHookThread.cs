using System.Runtime.InteropServices;

namespace Glance.App;

/// <summary>
/// Shared STA message-pump thread for WH_*_LL hooks.
/// Install/uninstall hooks on this thread only; never Sleep or touch the clipboard here.
/// </summary>
internal sealed class LowLevelHookThread : IDisposable
{
    public const int WmQuit = 0x0012;

    private readonly object _gate = new();
    private readonly string _name;
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _stop;
    private Action? _onStart;
    private Action? _onStop;
    private Func<Msg, bool>? _onMessage;

    public LowLevelHookThread(string name) => _name = name;

    public uint ThreadId
    {
        get { lock (_gate) return _threadId; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _thread is not null; }
    }

    public void Start(Action onStart, Action onStop, Func<Msg, bool>? onMessage = null)
    {
        lock (_gate)
        {
            if (_thread is not null) return;
            _onStart = onStart;
            _onStop = onStop;
            _onMessage = onMessage;
            _stop = false;
            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = _name,
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    public void Stop()
    {
        _stop = true;
        Thread? thread;
        uint tid;
        lock (_gate)
        {
            thread = _thread;
            tid = _threadId;
        }
        if (thread is null) return;
        if (tid != 0)
            PostThreadMessage(unchecked((int)tid), WmQuit, IntPtr.Zero, IntPtr.Zero);
        var exited = false;
        try { exited = thread.Join(1500); } catch { /* ignore */ }
        lock (_gate)
        {
            // If Join timed out the thread is still alive — keep _thread set so a later
            // Start() refuses to spawn a duplicate while this one is still draining.
            if (exited && ReferenceEquals(_thread, thread))
            {
                _thread = null;
                _threadId = 0;
            }
        }
    }

    public void Post(int msg, IntPtr wParam, IntPtr lParam)
    {
        uint tid;
        lock (_gate) tid = _threadId;
        if (tid != 0)
            PostThreadMessage(unchecked((int)tid), msg, wParam, lParam);
    }

    public void Dispose() => Stop();

    private void ThreadMain()
    {
        lock (_gate) _threadId = GetCurrentThreadId();
        try
        {
            _onStart?.Invoke();
            while (!_stop && GetMessage(out var msg, IntPtr.Zero, 0, 0))
            {
                if (msg.message == WmQuit) break;
                if (_onMessage is not null && _onMessage(msg))
                    continue;
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            try { _onStop?.Invoke(); } catch { /* ignore */ }
            lock (_gate)
            {
                _threadId = 0;
                if (ReferenceEquals(_thread, Thread.CurrentThread)) _thread = null;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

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
