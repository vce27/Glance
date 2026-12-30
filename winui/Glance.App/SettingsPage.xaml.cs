using System.Runtime.InteropServices;
using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Glance.App;

public sealed partial class SettingsPage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private TranslatorSettings _settings = new();
    private bool _loadingUi;
    private Button? _hotkeyRecordingButton;
    private string? _hotkeyRecordingPrevious;
    private LowLevelHookThread? _hotkeyHookThread;
    private HookProc? _hotkeyHookProc;
    private IntPtr _hotkeyHookHandle;
    private int _hotkeyKeyHandled;
    private Microsoft.UI.Dispatching.DispatcherQueue? _hotkeyRecordingQueue;
    private bool _updateApplying;
    private bool _hotkeysSuspended;
    private const string HotkeyEmptyLabel = "点击设置快捷键";
    private const string HotkeyRecordingLabel = "按下快捷键…";

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        // Keep Esc as a page-wide accelerator, but never show WinUI's auto accelerator
        // tooltip (a floating "Esc" keycap that looked like stray UI over the page).
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var esc = new KeyboardAccelerator { Key = VirtualKey.Escape };
        esc.Invoked += OnEscapeInvoked;
        KeyboardAccelerators.Add(esc);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ReloadFromStore();
        if (_services.MainWindow is MainWindow main)
        {
            main.SetChromeTitle("设置", showBack: true);
            main.SnapToContent(forceCompactWidth: true);
            main.DispatcherQueue.TryEnqueue(() => main.SnapToContent(forceCompactWidth: true));
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _services.Capture.ComparePreferenceChanged += OnComparePreferenceChanged;
        _services.Updates.StateChanged += OnUpdateStateChanged;
        ReloadFromStore();
        if (_services.MainWindow is MainWindow main)
            main.DispatcherQueue.TryEnqueue(() => main.SnapToContent());
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelHotkeyRecording(restore: true);
        _services.Capture.ComparePreferenceChanged -= OnComparePreferenceChanged;
        _services.Updates.StateChanged -= OnUpdateStateChanged;
    }

    private void OnComparePreferenceChanged(bool show)
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (_loadingUi || CompareOverlaySwitch.IsOn == show) return;
            _loadingUi = true;
            CompareOverlaySwitch.IsOn = show;
            _loadingUi = false;
        });

    private void OnUpdateStateChanged()
        => DispatcherQueue.TryEnqueue(RefreshUpdateUi);

    public void CancelTransientUi() => CancelHotkeyRecording(restore: true);

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_hotkeyRecordingButton is not null)
        {
            CancelHotkeyRecording(restore: true);
            SetLocalStatus("");
            args.Handled = true;
            return;
        }

        args.Handled = true;
        _services.CloseSettingsPage();
    }

    private void ReloadFromStore()
    {
        _loadingUi = true;
        _settings = _services.Store.LoadSettings();
        AutostartSwitch.IsOn = _settings.Autostart;
        DisableWinKeySwitch.IsOn = _settings.DisableWinKey;
        CompareOverlaySwitch.IsOn = _settings.ShowCompareOverlay;
        ApplyToolbarOpacityUi(_settings.ToolbarOpacity);
        WordCaptureSwitch.IsOn = _settings.WordCaptureEnabled;
        ApplyWordCaptureModeUi(_settings.WordCaptureMode);
        WordCaptureModePanel.Visibility = _settings.WordCaptureEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        AutoUpdateSwitch.IsOn = _settings.AutoCheckUpdates;
        SetHotkeyButton(HotkeyButton, HotkeyParser.Canonicalize(_settings.Hotkey));
        SetHotkeyButton(CopyHotkeyButton, HotkeyParser.Canonicalize(_settings.CopyHotkey));
        SetHotkeyButton(PopupHotkeyButton, HotkeyParser.Canonicalize(_settings.PopupShortcut));
        CustomProxyBox.Text = _settings.CustomProxy;
        LlmBaseUrlBox.Text = _settings.LlmConfig.BaseUrl;
        LlmApiKeyBox.Password = _settings.LlmConfig.ApiKey;
        LlmModelBox.Text = _settings.LlmConfig.Model;
        if (_settings.TextTranslateEngine == TextTranslateEngine.Llm)
            EngineLlm.IsChecked = true;
        else
            EngineBing.IsChecked = true;
        ApplyProxyUi();
        LlmPanel.Visibility = _settings.TextTranslateEngine == TextTranslateEngine.Llm
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!_updateApplying)
            RefreshUpdateUi();
        _loadingUi = false;
    }

    private void ApplyProxyUi()
    {
        switch (_settings.ProxyMode)
        {
            case ProxyMode.Custom:
                ProxyCustom.IsChecked = true;
                break;
            case ProxyMode.None:
                ProxyNone.IsChecked = true;
                break;
            default:
                ProxySystem.IsChecked = true;
                break;
        }
        CustomProxyBox.Visibility = _settings.ProxyMode == ProxyMode.Custom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetLocalStatus(string? msg) => StatusText.Text = msg ?? "";

    private bool Persist()
    {
        if (_loadingUi) return true;

        string? prevHotkey = null;
        string? prevCopy = null;
        string? prevPopup = null;
        var recording = _hotkeyRecordingButton is not null;
        var nextHotkey = recording ? null : ReadHotkeyButton(HotkeyButton) ?? "";
        var nextCopy = recording ? null : ReadHotkeyButton(CopyHotkeyButton) ?? "";
        var nextPopup = recording ? null : ReadHotkeyButton(PopupHotkeyButton);
        var conflict = !recording && HasHotkeyConflict(nextHotkey, nextCopy, nextPopup);

        _settings = _services.Store.Update(prev =>
        {
            prevHotkey = prev.Hotkey;
            prevCopy = prev.CopyHotkey;
            prevPopup = prev.PopupShortcut;

            prev.Autostart = AutostartSwitch.IsOn;
            prev.DisableWinKey = DisableWinKeySwitch.IsOn;
            prev.ShowCompareOverlay = CompareOverlaySwitch.IsOn;
            prev.ToolbarOpacity = ReadToolbarOpacity();
            prev.WordCaptureEnabled = WordCaptureSwitch.IsOn;
            prev.WordCaptureMode = ReadWordCaptureMode();
            prev.CustomProxy = CustomProxyBox.Text.Trim();
            prev.LlmConfig.BaseUrl = LlmBaseUrlBox.Text.Trim();
            prev.LlmConfig.ApiKey = LlmApiKeyBox.Password;
            prev.LlmConfig.Model = LlmModelBox.Text.Trim();
            prev.AutoCheckUpdates = AutoUpdateSwitch.IsOn;
            prev.TextTranslateEngine = EngineLlm.IsChecked == true
                ? TextTranslateEngine.Llm
                : TextTranslateEngine.Bing;
            if (ProxyCustom.IsChecked == true) prev.ProxyMode = ProxyMode.Custom;
            else if (ProxyNone.IsChecked == true) prev.ProxyMode = ProxyMode.None;
            else prev.ProxyMode = ProxyMode.System;

            if (recording || conflict) return;
            prev.Hotkey = nextHotkey ?? "";
            prev.CopyHotkey = nextCopy ?? "";
            prev.PopupShortcut = nextPopup;
        });
        _services.Updates.SetAutomaticUpdates(_settings.AutoCheckUpdates);

        if (conflict)
        {
            SetLocalStatus("热键冲突：同一快捷键不能用于多项，请改其中一个");
            SetHotkeyButton(HotkeyButton, string.IsNullOrEmpty(prevHotkey) ? null : prevHotkey);
            SetHotkeyButton(CopyHotkeyButton, string.IsNullOrEmpty(prevCopy) ? null : prevCopy);
            SetHotkeyButton(PopupHotkeyButton, prevPopup);
            _services.ApplyAutostart(_settings.Autostart);
            _ = _services.TryReregisterHotkeys(_settings, out _);
            _hotkeysSuspended = false;
            return false;
        }

        _services.ApplyAutostart(_settings.Autostart);
        if (recording) return true;

        // Only touch RegisterHotKey when a chord actually changed (or after recording
        // suspended them) — committing proxy/model fields must not blink the hotkeys.
        var hotkeysChanged = _hotkeysSuspended
            || !string.Equals(prevHotkey ?? "", _settings.Hotkey ?? "", StringComparison.Ordinal)
            || !string.Equals(prevCopy ?? "", _settings.CopyHotkey ?? "", StringComparison.Ordinal)
            || !string.Equals(prevPopup ?? "", _settings.PopupShortcut ?? "", StringComparison.Ordinal);
        if (!hotkeysChanged)
            return true;

        if (!_services.TryReregisterHotkeys(_settings, out var failed) && failed.Count > 0)
        {
            _settings = _services.Store.Update(s =>
            {
                if (failed.Exists(f => f.StartsWith("截屏翻译", StringComparison.Ordinal)))
                {
                    s.Hotkey = prevHotkey ?? "";
                    SetHotkeyButton(HotkeyButton, string.IsNullOrEmpty(prevHotkey) ? null : prevHotkey);
                }
                if (failed.Exists(f => f.StartsWith("OCR 复制", StringComparison.Ordinal)))
                {
                    s.CopyHotkey = prevCopy ?? "";
                    SetHotkeyButton(CopyHotkeyButton, string.IsNullOrEmpty(prevCopy) ? null : prevCopy);
                }
                if (failed.Exists(f => f.StartsWith("弹出主窗", StringComparison.Ordinal)))
                {
                    s.PopupShortcut = prevPopup;
                    SetHotkeyButton(PopupHotkeyButton, prevPopup);
                }
            });
            _ = _services.TryReregisterHotkeys(_settings, out _);
            _hotkeysSuspended = false;
            return false;
        }

        // Persist any Canonicalize() mutations from TryReregisterHotkeys.
        _services.Store.SaveSettings(_settings);
        _hotkeysSuspended = false;
        return true;
    }

    private static bool HasHotkeyConflict(string? a, string? b, string? c)
    {
        static string? Norm(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            return HotkeyParser.Canonicalize(s)?.ToUpperInvariant() ?? s.Trim().ToUpperInvariant();
        }
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in new[] { Norm(a), Norm(b), Norm(c) })
        {
            if (item is null) continue;
            if (!set.Add(item)) return true;
        }
        return false;
    }

    private void OnEngineChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        LlmPanel.Visibility = EngineLlm.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Persist();
    }

    private void OnProxyChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        CustomProxyBox.Visibility = ProxyCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Persist();
    }

    private void OnFieldCommit(object sender, RoutedEventArgs e) => Persist();

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        Persist();
        if (ReferenceEquals(sender, WordCaptureSwitch))
        {
            WordCaptureModePanel.Visibility = WordCaptureSwitch.IsOn
                ? Visibility.Visible
                : Visibility.Collapsed;
            _services.ApplyWordCapture(WordCaptureSwitch.IsOn, ReadWordCaptureMode());
        }
        if (ReferenceEquals(sender, DisableWinKeySwitch))
            _services.ApplyWinKeyBlock(DisableWinKeySwitch.IsOn);
    }

    private void OnWordCaptureModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        Persist();
        _services.ApplyWordCapture(WordCaptureSwitch.IsOn, ReadWordCaptureMode());
    }

    private void OnToolbarOpacityChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        Persist();
    }

    private void ApplyToolbarOpacityUi(OverlayToolbarOpacity mode)
    {
        switch (mode)
        {
            case OverlayToolbarOpacity.Translucent:
                ToolbarTranslucent.IsChecked = true;
                break;
            case OverlayToolbarOpacity.Transparent:
                ToolbarTransparent.IsChecked = true;
                break;
            default:
                ToolbarOpaque.IsChecked = true;
                break;
        }
    }

    private OverlayToolbarOpacity ReadToolbarOpacity()
    {
        if (ToolbarTranslucent.IsChecked == true) return OverlayToolbarOpacity.Translucent;
        if (ToolbarTransparent.IsChecked == true) return OverlayToolbarOpacity.Transparent;
        return OverlayToolbarOpacity.Opaque;
    }

    private void ApplyWordCaptureModeUi(WordCaptureMode mode)
    {
        switch (mode)
        {
            case WordCaptureMode.Auto:
                CaptureModeAuto.IsChecked = true;
                break;
            case WordCaptureMode.DoubleCtrl:
                CaptureModeDoubleCtrl.IsChecked = true;
                break;
            default:
                CaptureModeIcon.IsChecked = true;
                break;
        }
    }

    private WordCaptureMode ReadWordCaptureMode()
    {
        if (CaptureModeAuto.IsChecked == true) return WordCaptureMode.Auto;
        if (CaptureModeDoubleCtrl.IsChecked == true) return WordCaptureMode.DoubleCtrl;
        return WordCaptureMode.Icon;
    }

    private void OnLlmApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        _services.Store.Update(s => s.LlmConfig.ApiKey = LlmApiKeyBox.Password);
    }

    private static void SetHotkeyButton(Button button, string? combo)
        => button.Content = string.IsNullOrWhiteSpace(combo) ? HotkeyEmptyLabel : combo;

    private static string? ReadHotkeyButton(Button button)
    {
        var text = button.Content?.ToString()?.Trim();
        if (string.IsNullOrEmpty(text) || text is HotkeyEmptyLabel or HotkeyRecordingLabel)
            return null;
        return HotkeyParser.Canonicalize(text) ?? text;
    }

    private void OnHotkeyRecordClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (_hotkeyRecordingButton == btn)
        {
            CancelHotkeyRecording(restore: true);
            return;
        }

        CancelHotkeyRecording(restore: true);
        _hotkeyRecordingButton = btn;
        _hotkeyRecordingPrevious = ReadHotkeyButton(btn);
        btn.Content = HotkeyRecordingLabel;
        btn.Focus(FocusState.Programmatic);
        SetLocalStatus("请按下快捷键（Esc 取消，Backspace 清空）");
        _hotkeysSuspended = true;
        _services.SuspendHotkeys();
        StartHotkeyHook();
    }

    /// <summary>用低级键盘钩子捕获热键，取代 32ms 轮询，快速点按不会漏录。</summary>
    private void StartHotkeyHook()
    {
        StopHotkeyHook();
        _hotkeyKeyHandled = 0;
        _hotkeyModBits = 0;
        _hotkeyRecordingQueue = DispatcherQueue;
        var thread = new LowLevelHookThread("glance-hotkey-record");
        _hotkeyHookThread = thread;
        thread.Start(
            onStart: () =>
            {
                _hotkeyHookProc = HotkeyHookCallback;
                _hotkeyHookHandle = SetWindowsHookEx(WhKeyboardLl, _hotkeyHookProc, GetModuleHandle(null), 0);
            },
            onStop: () =>
            {
                if (_hotkeyHookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hotkeyHookHandle);
                    _hotkeyHookHandle = IntPtr.Zero;
                }
            });
    }

    private void StopHotkeyHook()
    {
        var thread = _hotkeyHookThread;
        _hotkeyHookThread = null;
        if (thread is not null)
        {
            try { thread.Stop(); } catch { /* ignore */ }
        }
        _hotkeyHookHandle = IntPtr.Zero;
        _hotkeyHookProc = null;
        _hotkeyModBits = 0;
    }

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int ModCtrlBit = 1;
    private const int ModAltBit = 2;
    private const int ModShiftBit = 4;
    private const int ModWinBit = 8;
    private int _hotkeyModBits;

    private void UpdateModifierBits(int vk, bool down)
    {
        var bit = vk switch
        {
            0x11 or 0xA2 or 0xA3 => ModCtrlBit,
            0x12 or 0xA4 or 0xA5 => ModAltBit,
            0x10 or 0xA0 or 0xA1 => ModShiftBit,
            0x5B or 0x5C => ModWinBit,
            _ => 0,
        };
        if (bit == 0) return;
        if (down) _hotkeyModBits |= bit;
        else _hotkeyModBits &= ~bit;
    }

    private IntPtr HotkeyHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                var vk = info.VkCode;
                var isDown = msg is WmKeyDown or WmSysKeyDown;
                UpdateModifierBits(vk, isDown);
                if (isDown && Volatile.Read(ref _hotkeyKeyHandled) == 0)
                {
                    var handled = HandleHotkeyDown(vk);
                    if (handled) Interlocked.Exchange(ref _hotkeyKeyHandled, 1);
                }
            }
        }
        return CallNextHookEx(_hotkeyHookHandle, nCode, wParam, lParam);
    }

    private bool HandleHotkeyDown(int vk)
    {
        // 忽略纯修饰键（左右变体也算修饰键）。
        if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
            return false;

        var ctrl = (_hotkeyModBits & ModCtrlBit) != 0;
        var alt = (_hotkeyModBits & ModAltBit) != 0;
        var shift = (_hotkeyModBits & ModShiftBit) != 0;
        var win = (_hotkeyModBits & ModWinBit) != 0;
        var queue = _hotkeyRecordingQueue;
        if (queue is null) return false;

        if (vk == 0x1B && !ctrl && !alt && !shift && !win)
        {
            queue.TryEnqueue(() =>
            {
                if (_hotkeyRecordingButton is null) return;
                CancelHotkeyRecording(restore: true);
                SetLocalStatus("");
            });
            return true;
        }

        if (vk is 0x08 or 0x2E && !ctrl && !alt && !shift && !win)
        {
            queue.TryEnqueue(OnHotkeyCleared);
            return true;
        }

        var combo = HotkeyParser.FormatCapture(ctrl, alt, shift, win, (uint)vk);
        if (combo is null) return false;
        queue.TryEnqueue(() => OnHotkeyCaptured(combo));
        return true;
    }

    private void OnHotkeyCleared()
    {
        var btn = _hotkeyRecordingButton;
        if (btn is null) return;
        StopHotkeyHook();
        SetHotkeyButton(btn, null);
        _hotkeyRecordingButton = null;
        _hotkeyRecordingPrevious = null;
        var ok = Persist();
        SetLocalStatus(ok ? "已清空热键" : "热键已清空，但重新注册失败，请重试");
    }

    private void OnHotkeyCaptured(string combo)
    {
        var target = _hotkeyRecordingButton;
        if (target is null) return;
        StopHotkeyHook();
        _hotkeyRecordingButton = null;
        _hotkeyRecordingPrevious = null;

        if (!IsHotkeyRegisterable(combo))
        {
            SetHotkeyButton(target, ReadHotkeyButtonFromSettings(target));
            _ = _services.TryReregisterHotkeys(_services.Store.LoadSettings(), out _);
            _hotkeysSuspended = false;
            SetLocalStatus($"该快捷键 {combo} 已被占用，请换一个");
            return;
        }

        SetHotkeyButton(target, combo);
        var ok = Persist();
        SetLocalStatus(ok ? "热键已设为 " + combo : "该快捷键可能已被占用，请换一个");
    }

    private string? ReadHotkeyButtonFromSettings(Button btn)
    {
        var s = _services.Store.LoadSettings();
        if (ReferenceEquals(btn, HotkeyButton)) return HotkeyParser.Canonicalize(s.Hotkey);
        if (ReferenceEquals(btn, CopyHotkeyButton)) return HotkeyParser.Canonicalize(s.CopyHotkey);
        if (ReferenceEquals(btn, PopupHotkeyButton)) return HotkeyParser.Canonicalize(s.PopupShortcut);
        return null;
    }

    /// <summary>用 RegisterHotKey 试探一次，立即注销；失败说明被系统或其他程序占用。</summary>
    private static bool IsHotkeyRegisterable(string combo)
    {
        if (!HotkeyParser.TryParse(combo, out var spec)) return false;
        const int probeId = 0x7F55;
        var ok = RegisterHotKey(IntPtr.Zero, probeId, spec.Modifiers, spec.VirtualKey);
        if (!ok && (spec.Modifiers & HotkeySpec.ModNoRepeat) != 0)
            ok = RegisterHotKey(IntPtr.Zero, probeId, spec.Modifiers & ~HotkeySpec.ModNoRepeat, spec.VirtualKey);
        if (ok) UnregisterHotKey(IntPtr.Zero, probeId);
        return ok;
    }

    private void CancelHotkeyRecording(bool restore)
    {
        StopHotkeyHook();
        if (_hotkeyRecordingButton is null) return;
        if (restore)
            SetHotkeyButton(_hotkeyRecordingButton, _hotkeyRecordingPrevious);
        _hotkeyRecordingButton = null;
        _hotkeyRecordingPrevious = null;
        _ = _services.TryReregisterHotkeys(_services.Store.LoadSettings(), out _);
        _hotkeysSuspended = false;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public int VkCode;
        public int ScanCode;
        public int Flags;
        public int Time;
        public UIntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void RefreshUpdateUi()
    {
        var updates = _services.Updates;
        var installed = updates.IsInstalled;
        var outcome = updates.LastCheck;
        AutoUpdateSwitch.IsEnabled = installed;
        AutoUpdateHint.Text = installed
            ? "在后台下载，退出 Glance 后自动安装。"
            : "当前为构建版（本地编译，非安装版），不支持自动更新。";
        var available = outcome?.Kind == UpdateCheckKind.UpdateAvailable;
        UpdateNotesPanel.Visibility = available && !string.IsNullOrWhiteSpace(outcome?.Notes)
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateNotesText.Text = outcome?.Notes ?? "";
        UpdateProgressBar.Visibility = updates.IsDownloading || updates.IsDownloadReady
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.IsIndeterminate = updates.IsDownloading && updates.DownloadProgress == 0;
        UpdateProgressBar.Value = updates.DownloadProgress;
        ApplyUpdateButton.Visibility = available && !updates.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
        ApplyUpdateButton.IsEnabled = !_updateApplying;
        ApplyUpdateButton.Content = updates.IsDownloadReady ? "立即重启更新"
            : string.IsNullOrWhiteSpace(updates.DownloadError) ? "后台下载" : "重试下载";
        ManualDownloadButton.Visibility = outcome?.Kind is UpdateCheckKind.Failed or UpdateCheckKind.NotInstalled
            || !string.IsNullOrWhiteSpace(updates.DownloadError) ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatusText.Text = available
            ? updates.IsDownloadReady ? $"v{outcome!.RemoteVersion} 已就绪" + (AutoUpdateSwitch.IsOn ? "，退出时自动安装" : "")
                : updates.IsDownloading ? (updates.DownloadProgress == 0
                    ? $"正在连接并准备下载 v{outcome!.RemoteVersion}…"
                    : $"正在后台下载 v{outcome!.RemoteVersion} · {updates.DownloadProgress}%")
                : !string.IsNullOrWhiteSpace(updates.DownloadError) ? $"v{outcome!.RemoteVersion} 下载失败，可重试"
                : $"发现 v{outcome!.RemoteVersion}"
            : outcome?.Kind switch
            {
                UpdateCheckKind.UpToDate => $"当前版本 v{updates.CurrentVersionDisplay} · 已是最新",
                UpdateCheckKind.Failed => "检查失败，请稍后重试",
                UpdateCheckKind.NotInstalled => $"当前版本 v{updates.CurrentVersionDisplay} · 构建版（不支持自动更新）",
                _ => installed
                    ? $"当前版本 v{updates.CurrentVersionDisplay}"
                    : $"当前版本 v{updates.CurrentVersionDisplay} · 构建版",
            };
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        ApplyUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            var outcome = await _services.Updates.CheckAsync();
            if (outcome.Kind == UpdateCheckKind.UpdateAvailable)
                _services.Updates.StartBackgroundDownload();
            RefreshUpdateUi();
            SetLocalStatus(outcome.Kind switch
            {
                UpdateCheckKind.UpdateAvailable when _services.Updates.IsDownloadReady
                    => $"v{outcome.RemoteVersion} 已就绪，可安装",
                UpdateCheckKind.UpdateAvailable
                    => $"发现 v{outcome.RemoteVersion}，可下载安装",
                UpdateCheckKind.Failed => outcome.Message.Split('\n')[0],
                UpdateCheckKind.NotInstalled => "当前为构建版（非安装版），不支持自动更新",
                _ => "已是最新版本",
            });
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
            RefreshUpdateUi();
        }
    }

    private async void OnApplyUpdateClick(object sender, RoutedEventArgs e)
    {
        var ready = _services.Updates.IsDownloadReady;
        if (!ready)
        {
            // 未下载完成：这一按钮就是「后台下载」，不弹安装确认框。
            _services.Updates.StartBackgroundDownload();
            RefreshUpdateUi();
            return;
        }
        var confirm = new ContentDialog
        {
            Title = "安装更新",
            Content = "更新包已下载完成，安装后 Glance 会自动重启。",
            PrimaryButtonText = "安装并重启",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            RefreshUpdateUi();
            return;
        }

        _updateApplying = true;
        CheckUpdateButton.IsEnabled = false;
        ApplyUpdateButton.IsEnabled = false;
        ManualDownloadButton.IsEnabled = false;
        UpdateStatusText.Text = ready ? "正在安装更新…" : "正在下载更新…";
        var progress = new Progress<int>(p =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_updateApplying && !_services.Updates.IsDownloadReady)
                {
                    UpdateStatusText.Text = $"正在下载更新… {p}%";
                    UpdateProgressBar.Visibility = Visibility.Visible;
                    UpdateProgressBar.IsIndeterminate = false;
                    UpdateProgressBar.Value = Math.Clamp(p, 0, 100);
                }
            }));
        var result = await _services.Updates.ApplyAsync(progress);
        // ApplyUpdatesAndRestart normally exits; if we are still here, re-enable UI.
        _updateApplying = false;
        CheckUpdateButton.IsEnabled = true;
        ManualDownloadButton.IsEnabled = true;
        if (!result.Started)
        {
            UpdateStatusText.Text = result.Message + "。可点「手动下载安装包」兜底。";
            SetLocalStatus(result.Message);
            RefreshUpdateUi();
            return;
        }

        UpdateStatusText.Text = result.Message + "（未自动重启，请用手动下载安装包）";
        SetLocalStatus(UpdateStatusText.Text);
        RefreshUpdateUi();
    }

    private void OnManualDownloadClick(object sender, RoutedEventArgs e)
    {
        AppUpdateService.OpenManualSetupDownload();
        SetLocalStatus("已打开安装包下载，装好后可覆盖当前版本");
    }

    private async void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;
        var confirm = new ContentDialog
        {
            Title = "恢复默认设置",
            Content = "将把所有设置恢复为默认值（包括代理、大模型配置、热键、划词取词和更新选项），确定吗？",
            PrimaryButtonText = "恢复默认",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        CancelHotkeyRecording(restore: false);
        _services.Store.SaveSettings(new TranslatorSettings());
        ReloadFromStore();
        var s = _services.Store.LoadSettings();
        _services.Updates.SetAutomaticUpdates(s.AutoCheckUpdates);
        _services.ApplyAutostart(s.Autostart);
        _services.ApplyWordCapture(s.WordCaptureEnabled, s.WordCaptureMode);
        _services.ApplyWinKeyBlock(s.DisableWinKey);
        _services.ApplyPin(s.PinOnTop);
        _ = _services.TryReregisterHotkeys(s, out _);
        SetLocalStatus("已恢复默认设置");
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
    {
        TestConnectionButton.IsEnabled = false;
        TestConnectionText.Text = "正在测试连接…";
        try
        {
            var settings = _services.Store.LoadSettings();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                if (settings.TextTranslateEngine == TextTranslateEngine.Llm)
                {
                    var client = new LlmTranslateClient();
                    var result = await client.TranslateAsync("hello", "en", "zh-CHS", settings, cts.Token);
                    TestConnectionText.Text = string.IsNullOrWhiteSpace(result.TranslatedText)
                        ? "大模型已连通，但返回为空，请检查模型名称"
                        : "大模型连接正常";
                }
                else
                {
                    var client = new BingTranslateClient();
                    var result = await client.TranslateAsync("hello", "en", "zh-CHS", settings, cts.Token);
                    TestConnectionText.Text = string.IsNullOrWhiteSpace(result.TranslatedText)
                        ? "必应已连通，但返回为空，请稍后再试"
                        : "必应翻译连接正常";
                }
            }
            catch (OperationCanceledException)
            {
                TestConnectionText.Text = "连接超时，请检查网络或代理设置";
            }
            catch (InvalidOperationException ex)
            {
                TestConnectionText.Text = "连接失败：" + FriendlyProbeError(ex.Message);
            }
            catch (Exception ex)
            {
                TestConnectionText.Text = "连接失败" + AppServices.FriendlyErrorSuffix(ex);
            }
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private static string FriendlyProbeError(string? message)
    {
        var msg = message ?? "";
        if (msg.Contains("429", StringComparison.Ordinal) || msg.Contains("频繁", StringComparison.Ordinal))
            return "请求过于频繁，被服务器限流，请稍后再试";
        if (msg.Contains("Captcha", StringComparison.OrdinalIgnoreCase) || msg.Contains("auth", StringComparison.OrdinalIgnoreCase))
            return "服务暂时拒绝请求，请稍后再试";
        return msg;
    }
}
