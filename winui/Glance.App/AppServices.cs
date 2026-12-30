using System.Diagnostics;
using System.Runtime.InteropServices;
using Glance.Capture;
using Glance.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Glance.App;

public sealed class AppServices
{
    public const string SilentStartArg = LaunchArgs.Minimized;
    public const string ShowStartArg = LaunchArgs.Show;

    public static bool ShouldStartMinimized(IEnumerable<string> args, bool startInTray = false)
        => LaunchArgs.ShouldStartMinimized(args, startInTray);

    private const int HotkeyIdTranslate = 0x4701;
    private const int HotkeyIdCopy = 0x4702;
    private const int HotkeyIdPopup = 0x4703;

    public static AppServices Current { get; private set; } = null!;

    public ConfigStore Store { get; } = new();
    public WordbookStore Wordbook { get; }
    public TranslationHistoryStore History { get; }
    public YoudaoClient Youdao { get; } = new();
    public YoudaoDictClient Dict { get; } = new();
    public CaptureService Capture { get; }
    private readonly BingTranslateClient _bingTranslate = new();
    private readonly LlmTranslateClient _llmTranslate = new();
    private readonly TranslationCache<TextTranslationResult> _textCache = new();
    public AppUpdateService Updates { get; }

    public MainWindow? MainWindow { get; set; }
    public bool MainWindowShown { get; private set; }
    public event Action<string, bool>? StatusChanged;
    public event Action<CaptureSessionResult>? CaptureCompleted;

    public void ReportStatus(string message, bool isTransient = false)
        => MainWindow?.DispatcherQueue.TryEnqueue(() => StatusChanged?.Invoke(message, isTransient));

    /// <summary>把底层异常翻译成用户可读的中文后缀；无法归类时返回空串。</summary>
    internal static string FriendlyErrorSuffix(Exception ex)
    {
        var msg = (ex.Message ?? "").ToLowerInvariant();
        if (ex is UnauthorizedAccessException || msg.Contains("access is denied") || msg.Contains("permission"))
            return "：没有权限访问屏幕或剪贴板，请检查系统隐私设置。";
        if (ex is System.Net.Http.HttpRequestException || msg.Contains("network") || msg.Contains("connection"))
            return "：网络连接失败，请检查网络或代理设置。";
        if (ex is TimeoutException || msg.Contains("timeout") || msg.Contains("timed out"))
            return "：操作超时，请稍后重试。";
        if (msg.Contains("bitmap") || msg.Contains("gdi") || msg.Contains("graphics"))
            return "：屏幕图像处理失败，请重试。";
        if (msg.Contains("clipboard"))
            return "：剪贴板被占用，请关闭占用剪贴板的程序后重试。";
        return "，请重试。";
    }

    private WordbookWindow? _wordbookWindow;
    private HistoryWindow? _historyWindow;
    private WordCaptureWindow? _wordCaptureWindow;
    private WordCaptureIconHost? _wordCaptureIcon;
    private readonly WordCaptureService _wordCapture = new();
    private readonly WinKeyBlockService _winKeyBlock = new();
    private readonly HotkeyWindow _hotkeys = new();
    private TrayIconHost? _tray;
    private Mutex? _singleInstance;
    private EventWaitHandle? _activateEvent;
    private Thread? _activateThread;
    private volatile bool _activateStop;
    private volatile bool _pendingActivate;
    private string? _prefetchWord;
    private Task<DictLookup?>? _prefetchTask;
    private CancellationTokenSource? _prefetchCts;
    private int _wordLookupVersion;

    public event Action<bool>? WordCaptureChanged;
    /// <summary>Fired after生词本 add/remove so MainPage / 划词 star stay in sync.</summary>
    public event Action? WordbookChanged;

    public void NotifyWordbookChanged()
    {
        try { WordbookChanged?.Invoke(); } catch { /* ignore */ }
        RefreshWordbookWindow();
    }

    public async Task SaveWordAsync(string word, string translation, string? phonetic, DictLookup? lookup)
    {
        var entry = Wordbook.Upsert(word, translation, phonetic, lookup);
        NotifyWordbookChanged();
        if (lookup is null && await EnrichWordAsync(entry))
            NotifyWordbookChanged();
    }

    public async Task<bool> EnrichWordAsync(WordbookEntry entry, CancellationToken ct = default)
    {
        try
        {
            var lookup = await Dict.LookupAsync(entry.Word, Store.LoadSettings(), ct);
            if (lookup is null || (lookup.Senses.Count == 0 && lookup.Alternatives.Count == 0)) return false;
            return Wordbook.UpdateLookup(entry.Id, lookup);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Wordbook lookup: " + ex.Message);
            return false;
        }
    }
    // Debug builds use a separate mutex so `dotnet run` / local exe does not
    // hand focus to the installed Velopack app under %LocalAppData%\Glance.
#if DEBUG
    private const string ActivateEventName = @"Local\Glance.WinUI.Activate.Debug";
    private const string SingleInstanceMutexName = @"Local\Glance.WinUI.SingleInstance.Debug";
#else
    private const string ActivateEventName = @"Local\Glance.WinUI.Activate";
    private const string SingleInstanceMutexName = @"Local\Glance.WinUI.SingleInstance";
#endif

    public AppServices()
    {
        Wordbook = new WordbookStore(Store.BaseDir);
        History = new TranslationHistoryStore(Store.BaseDir);
        Capture = new CaptureService(Youdao, Store, _bingTranslate, _llmTranslate);
        Capture.TranslationCompleted += response => RecordHistory(
            string.Join("\n", response.Pairs.Select(p => p.Source)),
            string.Join("\n", response.Pairs.Select(p => p.Target)));
        var localUpdate = Environment.GetEnvironmentVariable("GLANCE_UPDATE_SOURCE");
        Updates = new AppUpdateService(localUpdate);
        Current = this;
    }

    public bool TryTakeSingleInstance()
    {
        _singleInstance = new Mutex(true, SingleInstanceMutexName, out var created);
        if (!created) return false;

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var thread = new Thread(ActivateLoop)
        {
            IsBackground = true,
            Name = "glance-activate",
        };
        _activateThread = thread;
        thread.Start();
        return true;
    }

    public static void SignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
        }
        catch { /* first instance not listening yet */ }
    }

    private void ActivateLoop()
    {
        // Block on the event instead of polling every 400 ms; ReleaseSingleInstance sets
        // _activateStop and signals the event to wake this thread.
        var ev = _activateEvent;
        if (ev is null) return;
        while (!_activateStop)
        {
            bool signaled;
            try { signaled = ev.WaitOne(Timeout.Infinite); }
            catch (ObjectDisposedException) { return; }
            if (_activateStop) return;
            if (!signaled && !_pendingActivate) continue;
            if (MainWindow is null)
            {
                _pendingActivate = true;
                continue;
            }
            _pendingActivate = false;
            MainWindow.DispatcherQueue.TryEnqueue(ShowMainWindow);
        }
    }

    public void ReleaseSingleInstance()
    {
        _activateStop = true;
        var ev = _activateEvent;
        try { ev?.Set(); } catch { /* ignore */ }
        var thread = _activateThread;
        _activateThread = null;
        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(1000); } catch { /* ignore */ }
        }
        _activateEvent = null;
        try { ev?.Dispose(); } catch { /* ignore */ }
        try { _singleInstance?.ReleaseMutex(); } catch { /* ignore */ }
        _singleInstance?.Dispose();
        _singleInstance = null;
    }

    public void InitializeShell(MainWindow window, bool startMinimized)
    {
        MainWindow = window;
        if (_pendingActivate)
        {
            _pendingActivate = false;
            ShowMainWindow();
        }
        var settings = Store.LoadSettings();
        Updates.SetAutomaticUpdates(settings.AutoCheckUpdates);
        ApplyPin(settings.PinOnTop);
        ApplyAutostart(settings.Autostart);
        _ = TryReregisterHotkeys(settings, out _);
        ApplyWordCapture(settings.WordCaptureEnabled, settings.WordCaptureMode);
        ApplyWinKeyBlock(settings.DisableWinKey);
        _wordCapture.TryOcrRegionAsync = OcrDragRegionAsync;
        _wordCapture.SelectionCaptured += OnWordSelectionCaptured;
        _wordCapture.PointerDown += OnWordCapturePointerDown;
        _wordCapture.SelectionTooLong += OnWordSelectionTooLong;

        try
        {
            _tray = new TrayIconHost(
                show: ShowMainWindow,
                quit: Quit,
                capture: () => _ = BeginCaptureAsync(CaptureMode.Translate));
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Tray initialization failed: " + ex);
        }

        SurfaceSettingsRecoveryWarning(window);

        window.Closed += (_, _) =>
        {
            // Close-to-tray handled in MainWindow; this is final exit.
            _hotkeys.UnregisterAll();
            _wordCapture.Dispose();
            _winKeyBlock.Dispose();
            _wordCaptureIcon?.Dispose();
            _wordCaptureIcon = null;
            _tray?.Dispose();
        };

        if (startMinimized && EnsureTrayAvailable())
        {
            HideMainWindow();
        }
        else
        {
            ShowMainWindow();
        }

#if DEBUG
        // GLANCE_DEBUG_LOOKUP=word → open划词图标+面板，方便本机自测拖拽/图标.
        var debugLookup = Environment.GetEnvironmentVariable("GLANCE_DEBUG_LOOKUP");
        if (!string.IsNullOrWhiteSpace(debugLookup))
        {
            var word = debugLookup.Trim();
            var log = Path.Combine(Path.GetTempPath(), "glance-debug-lookup.txt");
            try { File.WriteAllText(log, "env=" + word + "\n"); } catch { /* ignore */ }
            var t = window.DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(800);
            t.IsRepeating = false;
            t.Tick += (_, _) =>
            {
                try
                {
                    _wordCaptureIcon ??= new WordCaptureIconHost(window.DispatcherQueue);
                    _wordCaptureIcon.ShowFor(word, 420, 220, OpenWordCaptureLookup);
                    OpenWordCaptureLookup(word, 480, 280);
                    try { File.AppendAllText(log, "opened ok\n"); } catch { /* ignore */ }
                }
                catch (Exception ex)
                {
                    try { File.AppendAllText(log, ex.ToString()); } catch { /* ignore */ }
                }
            };
            t.Start();
        }
#endif
    }

    /// <summary>Tell the user when settings.json had to be repaired instead of wiping settings silently.</summary>
    private void SurfaceSettingsRecoveryWarning(MainWindow window)
    {
        var warning = Store.ConsumeLoadWarning();
        if (string.IsNullOrEmpty(warning)) return;
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1200);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_tray is { IsAvailable: true })
                _tray.ShowBalloon("设置已恢复", warning);
            else
                ReportStatus(warning, isTransient: false);
        };
        timer.Start();
    }

    public void ShowMainWindow()
    {
        if (MainWindow is null) return;
        var hwnd = WindowNative.GetWindowHandle(MainWindow);
        // Uncloak before show so the first painted frame is visible.
        SetWindowCloaked(hwnd, false);
        try { MainWindow.AppWindow.Show(); } catch { /* older path */ }
        // SW_SHOW (not SW_RESTORE): Restore re-applies a previous tall size and undoes our compact snap.
        ShowWindow(hwnd, 5); // SW_SHOW
        SetForegroundWindow(hwnd);
        MainWindow.Activate();
        // Snap after show so layout/DPI are real; enqueue once more after the first frame.
        if (MainWindow is MainWindow main)
        {
            main.SnapToContent(forceCompactWidth: true);
            main.DispatcherQueue.TryEnqueue(() => main.SnapToContent(forceCompactWidth: true));
        }
        MainWindowShown = true;
    }

    public void HideMainWindow()
    {
        if (MainWindow is null) return;
        var hwnd = WindowNative.GetWindowHandle(MainWindow);
        // Cloak removes the HWND from DWM composition immediately (Mica can
        // otherwise linger in CopyFromScreen for a frame or two after SW_HIDE).
        SetWindowCloaked(hwnd, true);
        try { MainWindow.AppWindow.Hide(); } catch { /* older path */ }
        ShowWindow(hwnd, 0); // SW_HIDE
        MainWindowShown = false;
    }

    private bool EnsureTrayAvailable() => _tray?.TryEnsureAdded() == true;

    public bool TryHideToTray()
    {
        if (!EnsureTrayAvailable()) return false;
        HideMainWindow();
        return true;
    }

    public void ToggleMainWindow()
    {
        if (MainWindowShown) HideMainWindow();
        else ShowMainWindow();
    }

    public void ApplyPin(bool pinned)
    {
        if (MainWindow is null) return;
        var presenter = MainWindow.AppWindow.Presenter as OverlappedPresenter;
        presenter?.SetBorderAndTitleBar(true, true);
        MainWindow.AppWindow.IsShownInSwitchers = true;
        // WinUI: use AppWindow AlwaysOnTop via OverlappedPresenter
        if (presenter is not null)
            presenter.IsAlwaysOnTop = pinned;
    }

    public void ApplyAutostart(bool enabled)
    {
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrEmpty(exe)) return;
        AutostartHelper.Apply(enabled, exe);
    }

    public void ApplyWinKeyBlock(bool enabled)
        => _winKeyBlock.SetEnabled(enabled);

    public void ApplyWordCapture(bool enabled, WordCaptureMode? mode = null)
    {
        if (mode is { } m)
            _wordCapture.SetMode(m);
        else
            _wordCapture.SetMode(Store.LoadSettings().WordCaptureMode);
        _wordCapture.SetEnabled(enabled);
        WordCaptureChanged?.Invoke(enabled);
    }

    public void DismissWordCapture()
    {
        Interlocked.Increment(ref _wordLookupVersion);
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            _wordCaptureIcon?.HideQuiet();
            _wordCaptureWindow?.HideQuiet();
        });
    }

    private async Task<string?> OcrDragRegionAsync(int x0, int y0, int x1, int y1)
    {
        try
        {
            var png = MonitorCapture.CaptureRegionPng(x0, y0, x1, y1);
            var settings = Store.LoadSettings();
            var (from, to) = LangResolve.ResolveForImage(settings.FromLang, settings.ToLang);
            var resp = await Youdao.TranslateImageAsync(
                png, "word.png", "image/png",
                from, to, settings);
            var parts = resp.Pairs
                .Select(p => (p.Source ?? "").Trim())
                .Where(s => s.Length > 0);
            var text = string.Join(" ", parts);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private void OnWordSelectionCaptured(string text, int screenX, int screenY)
    {
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            var mode = Store.LoadSettings().WordCaptureMode;
            _wordCaptureWindow?.HideQuiet();

            // Auto / DoubleCtrl（触发后）直接出释义；Icon 模式先出 chip。
            if (mode is WordCaptureMode.Auto or WordCaptureMode.DoubleCtrl)
            {
                _wordCaptureIcon?.HideQuiet();
                StartPrefetch(text);
                OpenWordCaptureLookup(text, screenX, screenY);
                return;
            }

            _wordCaptureIcon ??= new WordCaptureIconHost(
                MainWindow?.DispatcherQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            _wordCaptureIcon.ShowFor(text, screenX, screenY, OpenWordCaptureLookup, StartPrefetch);
        });
    }

    private void StartPrefetch(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (string.Equals(_prefetchWord, text, StringComparison.Ordinal)
            && _prefetchTask is { IsCompleted: false })
            return;

        _prefetchCts?.Cancel();
        _prefetchCts = new CancellationTokenSource();
        var cts = _prefetchCts;
        _prefetchWord = text;
        _prefetchTask = Dict.LookupAsync(text, Store.LoadSettings(), cts.Token);
    }

    private async void OpenWordCaptureLookup(string text, int screenX, int screenY)
    {
        var version = Interlocked.Increment(ref _wordLookupVersion);
        _wordCaptureIcon?.HideQuiet();
        DictLookup? hit = null;
        var word = text.Trim();
        var task = string.Equals(_prefetchWord, word, StringComparison.Ordinal) ? _prefetchTask : null;
        if (task is not null)
        {
            try { hit = await task.ConfigureAwait(false); }
            catch { /* live lookup in the window */ }
        }

        void Show()
        {
            if (version != Volatile.Read(ref _wordLookupVersion)) return;
            if (_wordCaptureWindow is null)
            {
                _wordCaptureWindow = new WordCaptureWindow();
                ApplyToolWindowThemes(Store.LoadSettings().UiTheme);
            }
            _wordCaptureWindow.ShowLookup(text, screenX, screenY, hit);
        }

        var dq = MainWindow?.DispatcherQueue;
        if (dq is null || dq.HasThreadAccess) Show();
        else dq.TryEnqueue(Show);
    }

    private void OnWordSelectionTooLong(int length)
    {
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (_tray is not null && _tray.IsAvailable)
                _tray.ShowBalloon("划词取词", $"选中的内容有 {length} 个字，超过查词上限 40 字。请只选中一个词，或改用截屏翻译。");
            else
                ReportStatus($"选中的内容有 {length} 个字，超过查词上限 40 字。请只选中一个词，或改用截屏翻译。", isTransient: false);
        });
    }

    private void OnWordCapturePointerDown(int screenX, int screenY)
    {
        Interlocked.Increment(ref _wordLookupVersion);
        // Terminal OCR popups often never get focus, so Deactivated never fires.
        MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            _wordCaptureIcon?.DismissIfOutside(screenX, screenY);
            _wordCaptureWindow?.DismissIfOutside(screenX, screenY);
        });
    }

    public void SuspendHotkeys() => _hotkeys.UnregisterAll();

    public async Task<TextTranslationResult> TranslateTextAsync(
        string text, string from, string to, TranslatorSettings settings, CancellationToken ct = default, bool bypassCache = false)
    {
        // 有道英汉互译：自动检测时中文↔英文互为对方，免手动切换。
        (from, to) = LangResolve.Resolve(from, to, text);
        var key = TranslationCache<TextTranslationResult>.Key($"text:{from}:{to}", System.Text.Encoding.UTF8.GetBytes(text), settings);
        ct.ThrowIfCancellationRequested();
        if (!bypassCache && _textCache.TryGet(key, out var cached)) return cached;
        var result = await (settings.TextTranslateEngine == TextTranslateEngine.Llm
            ? _llmTranslate.TranslateAsync(text, from, to, settings, ct)
            : _bingTranslate.TranslateAsync(text, from, to, settings, ct)).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(result.TranslatedText)) _textCache.Put(key, result);
        return result;
    }

    public void RecordHistory(string source, string target)
    {
        try
        {
            if (Store.LoadSettings().SaveTranslationHistory) History.Add(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    /// <returns>false if any chord failed to register; <paramref name="failed"/> lists labels.</returns>
    public bool TryReregisterHotkeys(TranslatorSettings settings, out List<string> failed)
    {
        failed = [];
        _hotkeys.UnregisterAll();
        _hotkeys.EnsureCreated();
        _hotkeys.OnHotkey = id =>
        {
            MainWindow?.DispatcherQueue.TryEnqueue(() =>
            {
                if (id == HotkeyIdTranslate) _ = BeginCaptureAsync(CaptureMode.Translate);
                else if (id == HotkeyIdCopy) _ = BeginCaptureAsync(CaptureMode.CopyText);
                else if (id == HotkeyIdPopup) ToggleMainWindow();
            });
        };

        (int id, string label, Func<string?> get, Action<string> set)[] slots =
        [
            (HotkeyIdTranslate, "截屏翻译", () => settings.Hotkey, v => settings.Hotkey = v),
            (HotkeyIdCopy, "OCR 复制", () => settings.CopyHotkey, v => settings.CopyHotkey = v),
            (HotkeyIdPopup, "弹出主窗", () => settings.PopupShortcut, v => settings.PopupShortcut = v),
        ];
        foreach (var (id, label, get, set) in slots)
        {
            var current = get();
            if (string.IsNullOrWhiteSpace(current)) continue;
            var raw = HotkeyParser.Canonicalize(current) ?? current;
            if (!HotkeyParser.TryParse(raw, out var chord) || !_hotkeys.Register(id, chord))
                failed.Add($"{label}({raw})");
            else
                set(raw);
        }
        if (failed.Count > 0)
            ReportStatus("热键注册失败: " + string.Join("、", failed) + "（可能被其他软件占用）");
        return failed.Count == 0;
    }

    public async Task<CaptureSessionResult> BeginCaptureAsync(CaptureMode mode)
    {
        if (Capture.IsBusy)
        {
            ReportStatus("已有截屏任务进行中", isTransient: true);
            return new CaptureSessionResult { Cancelled = true };
        }

        // Drop hotkey-recording so RegisterHotKey is armed again after capture.
        CancelTransientUi();
        DismissWordCapture();

        ReportStatus(mode == CaptureMode.CopyText ? "识别中…" : "截屏翻译中…");
        var wasShown = MainWindowShown;
        // 默认不抢回主窗：看完 overlay 译文应回到原页面。
        // 点复制/送入主窗则始终弹出主窗填入结果。
        var showMainAfter = false;
        var pinned = false;
        try
        {
            pinned = Store.LoadSettings().PinOnTop;
        }
        catch { /* ignore */ }

        // Drop AlwaysOnTop before hide so a pinned window cannot race above the overlay.
        if (pinned) ApplyPin(false);
        HideMainWindow();
        await WaitUntilMainWindowGoneAsync();
        try
        {
            var result = await Capture.RunAsync(mode);
            if (result.ClipboardOnly)
            {
                ReportStatus(string.IsNullOrWhiteSpace(result.CopiedText)
                    ? "未识别到文字"
                    : "已复制识别文字", isTransient: true);
            }
            else if (result.ApplyToMain)
            {
                showMainAfter = true;
                ReportStatus(string.IsNullOrWhiteSpace(result.CopiedText)
                    ? "已送入主窗口（未识别到原文）"
                    : "已送入主窗口（可点朗读）", isTransient: true);
            }
            else if (result.Cancelled)
                ReportStatus("");
            else if (result.Translation is not null)
                ReportStatus("截屏翻译完成", isTransient: true);

            // Only push capture into MainPage when the user asked to apply it.
            if (result.ApplyToMain)
                MainWindow?.DispatcherQueue.TryEnqueue(() => CaptureCompleted?.Invoke(result));
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("capture failed: " + ex);
            ReportStatus("截屏失败" + FriendlyErrorSuffix(ex));
            return new CaptureSessionResult { Cancelled = true };
        }
        finally
        {
            if (showMainAfter || (wasShown && !EnsureTrayAvailable()))
                ShowMainWindow();
            // Restore pin even when the window stayed hidden (hotkey-only capture).
            if (pinned)
                ApplyPin(true);
        }
    }

    public void CancelTransientUi()
    {
        if (MainWindow is MainWindow main)
            main.CancelSettingsTransientUi();
    }

    public void ShowSettingsWindow()
    {
        if (MainWindow is not MainWindow main) return;
        ShowMainWindow();
        main.NavigateSettings();
    }

    public void CloseSettingsPage()
    {
        if (MainWindow is not MainWindow main) return;
        if (!main.IsSettingsOpen) return;
        main.NavigateHome();
    }

    public void ShowWordbookWindow()
    {
        if (_wordbookWindow is null)
        {
            _wordbookWindow = new WordbookWindow();
            _wordbookWindow.Closed += (_, _) => _wordbookWindow = null;
            ApplyToolWindowThemes(Store.LoadSettings().UiTheme);
        }
        _wordbookWindow.Refresh();
        ToolWindow.Activate(_wordbookWindow);
    }

    public void RefreshWordbookWindow() => _wordbookWindow?.Refresh();

    public void ShowHistoryWindow()
    {
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow();
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            ApplyToolWindowThemes(Store.LoadSettings().UiTheme);
        }
        _historyWindow.Refresh();
        ToolWindow.Activate(_historyWindow);
    }

    public void ApplyToolWindowThemes(string? theme)
    {
        ToolWindow.ApplyTheme(_wordbookWindow, theme);
        ToolWindow.ApplyTheme(_historyWindow, theme);
        ToolWindow.ApplyTheme(_wordCaptureWindow, theme);
    }

    public void Quit()
    {
        _hotkeys.UnregisterAll();
        _wordCapture.Dispose();
        _winKeyBlock.Dispose();
        _wordCaptureIcon?.Dispose();
        _wordCaptureIcon = null;
        _tray?.Dispose();
        ReleaseSingleInstance();
        CancelTransientUi();
        try { _wordbookWindow?.Close(); } catch { /* ignore */ }
        try { _wordCaptureWindow?.Close(); } catch { /* ignore */ }
        if (MainWindow is MainWindow win)
            win.AllowClose();
        try
        {
            if (Store.LoadSettings().AutoCheckUpdates) Updates.ApplyOnExitIfReady();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        Updates.SetAutomaticUpdates(false);
        Application.Current.Exit();
    }

    /// <summary>
    /// Wait until the main HWND is no longer visible, then give DWM a short
    /// settle so Mica composition is gone before CopyFromScreen.
    /// </summary>
    private async Task WaitUntilMainWindowGoneAsync()
    {
        if (MainWindow is null) return;
        var hwnd = WindowNative.GetWindowHandle(MainWindow);
        var deadline = Environment.TickCount64 + 200;
        while (Environment.TickCount64 < deadline)
        {
            if (!IsWindowVisible(hwnd) && !MainWindow.AppWindow.IsVisible)
            {
                // Brief DWM settle so Mica/light chrome is gone before CopyFromScreen
                // (otherwise the grab sometimes contains a white flash of the main window).
                await Task.Delay(32);
                return;
            }
            await Task.Delay(16);
        }
    }

    private static void SetWindowCloaked(IntPtr hwnd, bool cloak)
    {
        if (hwnd == IntPtr.Zero) return;
        var value = cloak ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaCloak, ref value, sizeof(int));
    }

    private const int DwmwaCloak = 13;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
