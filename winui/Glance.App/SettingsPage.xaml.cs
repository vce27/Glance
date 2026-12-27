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
    private DispatcherTimer? _hotkeyPollTimer;
    private readonly HashSet<int> _hotkeyPollSeen = [];
    private bool _updateApplying;
    private const string HotkeyEmptyLabel = "点击设置快捷键";
    private const string HotkeyRecordingLabel = "按下快捷键…";

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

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
        else if (_settings.TextTranslateEngine == TextTranslateEngine.Offline)
            EngineOffline.IsChecked = true;
        else
            EngineBing.IsChecked = true;
        RefreshOfflinePack();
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

    private void Persist()
    {
        if (_loadingUi) return;

        string prevHotkey = "";
        string prevCopy = "";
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
            prev.WordCaptureEnabled = WordCaptureSwitch.IsOn;
            prev.WordCaptureMode = ReadWordCaptureMode();
            prev.CustomProxy = CustomProxyBox.Text.Trim();
            prev.LlmConfig.BaseUrl = LlmBaseUrlBox.Text.Trim();
            prev.LlmConfig.ApiKey = LlmApiKeyBox.Password;
            prev.LlmConfig.Model = LlmModelBox.Text.Trim();
            prev.AutoCheckUpdates = AutoUpdateSwitch.IsOn;
            prev.TextTranslateEngine = EngineOffline.IsChecked == true
                ? TextTranslateEngine.Offline
                : EngineLlm.IsChecked == true ? TextTranslateEngine.Llm : TextTranslateEngine.Bing;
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
            return;
        }

        _services.ApplyAutostart(_settings.Autostart);
        if (recording) return;

        if (!_services.TryReregisterHotkeys(_settings, out var failed) && failed.Count > 0)
        {
            _settings = _services.Store.Update(s =>
            {
                if (failed.Exists(f => f.StartsWith("截屏翻译", StringComparison.Ordinal)))
                {
                    s.Hotkey = prevHotkey;
                    SetHotkeyButton(HotkeyButton, string.IsNullOrEmpty(prevHotkey) ? null : prevHotkey);
                }
                if (failed.Exists(f => f.StartsWith("OCR 复制", StringComparison.Ordinal)))
                {
                    s.CopyHotkey = prevCopy;
                    SetHotkeyButton(CopyHotkeyButton, string.IsNullOrEmpty(prevCopy) ? null : prevCopy);
                }
                if (failed.Exists(f => f.StartsWith("弹出主窗", StringComparison.Ordinal)))
                {
                    s.PopupShortcut = prevPopup;
                    SetHotkeyButton(PopupHotkeyButton, prevPopup);
                }
            });
            _ = _services.TryReregisterHotkeys(_settings, out _);
        }
        else
        {
            // Persist any Canonicalize() mutations from TryReregisterHotkeys.
            _services.Store.SaveSettings(_settings);
        }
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

    private void RefreshOfflinePack()
    {
        var installed = _services.Offline.Pack.IsInstalled();
        OfflinePackStatus.Text = installed ? "英↔中语言包已安装" : "首次下载后可离线翻译英中文本。";
        OfflineDownloadButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnOfflineDownload(object sender, RoutedEventArgs e)
    {
        OfflineDownloadButton.IsEnabled = false;
        OfflinePackProgress.Visibility = Visibility.Visible;
        OfflinePackProgress.IsIndeterminate = true;
        try
        {
            var progress = new Progress<OfflineMtProgress>(p =>
            {
                OfflinePackStatus.Text = p.Message;
                OfflinePackProgress.IsIndeterminate = false;
                OfflinePackProgress.Value = p.Percent;
            });
            await _services.Offline.Pack.InstallAsync(null, progress);
            RefreshOfflinePack();
        }
        catch (Exception ex) { OfflinePackStatus.Text = $"下载失败，请重试。{ex.Message}"; }
        finally
        {
            OfflineDownloadButton.IsEnabled = true;
            OfflinePackProgress.Visibility = Visibility.Collapsed;
        }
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
        _services.SuspendHotkeys();
        _hotkeyPollSeen.Clear();
        for (var vk = 0x08; vk <= 0x87; vk++)
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                _hotkeyPollSeen.Add(vk);
        }
        _hotkeyPollTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
        _hotkeyPollTimer.Tick -= OnHotkeyPollTick;
        _hotkeyPollTimer.Tick += OnHotkeyPollTick;
        _hotkeyPollTimer.Start();
    }

    private void CancelHotkeyRecording(bool restore)
    {
        StopHotkeyPoll();
        if (_hotkeyRecordingButton is null) return;
        if (restore)
            SetHotkeyButton(_hotkeyRecordingButton, _hotkeyRecordingPrevious);
        _hotkeyRecordingButton = null;
        _hotkeyRecordingPrevious = null;
        _ = _services.TryReregisterHotkeys(_services.Store.LoadSettings(), out _);
    }

    private void StopHotkeyPoll()
    {
        if (_hotkeyPollTimer is null) return;
        _hotkeyPollTimer.Stop();
        _hotkeyPollTimer.Tick -= OnHotkeyPollTick;
        _hotkeyPollSeen.Clear();
    }

    private void OnHotkeyPollTick(object? sender, object e)
    {
        if (_hotkeyRecordingButton is null)
        {
            StopHotkeyPoll();
            return;
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        void Consider(int vk)
        {
            var down = Down(vk);
            if (!down)
            {
                _hotkeyPollSeen.Remove(vk);
                return;
            }
            if (!_hotkeyPollSeen.Add(vk)) return;
            if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C) return;

            if (vk == 0x1B)
            {
                CancelHotkeyRecording(restore: true);
                SetLocalStatus("");
                return;
            }

            if (vk is 0x08 or 0x2E)
            {
                var btn = _hotkeyRecordingButton!;
                StopHotkeyPoll();
                SetHotkeyButton(btn, null);
                _hotkeyRecordingButton = null;
                _hotkeyRecordingPrevious = null;
                Persist();
                SetLocalStatus("已清空热键");
                return;
            }

            var combo = HotkeyParser.FormatCapture(
                ctrl: Down(0x11),
                alt: Down(0x12),
                shift: Down(0x10),
                win: Down(0x5B) || Down(0x5C),
                virtualKey: (uint)vk);
            if (combo is null) return;

            var target = _hotkeyRecordingButton!;
            StopHotkeyPoll();
            SetHotkeyButton(target, combo);
            _hotkeyRecordingButton = null;
            _hotkeyRecordingPrevious = null;
            Persist();
            SetLocalStatus("热键已设为 " + combo);
        }

        for (var vk = 0x70; vk <= 0x87; vk++) Consider(vk);
        for (var vk = 0x30; vk <= 0x39; vk++) Consider(vk);
        for (var vk = 0x41; vk <= 0x5A; vk++) Consider(vk);
        for (var vk = 0x60; vk <= 0x6F; vk++) Consider(vk);
        foreach (var vk in (int[])[0x20, 0x09, 0x0D, 0x08, 0x2E, 0x2D, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x1B, 0xBB, 0xBD])
            Consider(vk);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private void RefreshUpdateUi()
    {
        var updates = _services.Updates;
        var outcome = updates.LastCheck;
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
                UpdateCheckKind.NotInstalled => $"v{updates.CurrentVersionDisplay} · 开发版不支持自动更新",
                _ => $"当前版本 v{updates.CurrentVersionDisplay}",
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
            _services.Updates.StartBackgroundDownload();
            RefreshUpdateUi();
            return;
        }
        var confirm = new ContentDialog
        {
            Title = "安装更新",
            Content = ready
                ? "更新包已下载完成，安装后 Glance 会自动重启。"
                : "将下载并安装新版本，完成后 Glance 会自动重启。",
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
}
