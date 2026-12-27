using System.Diagnostics;
using Glance.Capture;
using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;

namespace Glance.App;

public sealed class WordbookRow
{
    public string Id { get; init; } = "";
    public string Word { get; init; } = "";
    public string Phonetic { get; init; } = "";
    public string Translation { get; init; } = "";
    public bool HasPhonetic => !string.IsNullOrWhiteSpace(Phonetic);
}

public sealed class DictSenseRow
{
    public string Pos { get; init; } = "";
    public string Meaning { get; init; } = "";
}

public sealed partial class MainPage : Page
{
    private static readonly (string Value, string Label)[] Languages =
    [
        ("auto", "自动检测"),
        ("zh-CHS", "中文简体"),
        ("zh-CHT", "中文繁体"),
        ("en", "英语"),
        ("ja", "日语"),
        ("ko", "韩语"),
        ("fr", "法语"),
        ("de", "德语"),
        ("ru", "俄语"),
        ("es", "西班牙语"),
    ];

    private static readonly FontFamily FluentIcons = new("Segoe Fluent Icons");
    private const string GlyphVolume = "\uE767";
    private const string GlyphStop = "\uE71A";
    private const string GlyphSun = "\uE706";
    private const string GlyphMoon = "\uE708";
    private const string GlyphStar = "\uE734";
    private const string GlyphStarFill = "\uE735";

    private readonly AppServices _services;
    private readonly TtsPlayer _tts = new();
    private TranslatorSettings _settings = new();
    private int _translateSeq;
    private CancellationTokenSource? _translateCts;
    private DispatcherTimer? _debounce;
    private DispatcherTimer? _statusClear;
    private bool _loadingUi;
    private bool _syncingFavorite;
    private bool _suppressInputTranslate;
    private bool _ttsPlaying;
    private Button? _ttsActiveButton;
    private string _phonetic = "";
    private DictLookup? _dictLookup;
    private List<DictSenseRow> _dictRows = [];
    private bool _dictExpanded;
    private int _phoneticSeq;
    private bool _swapSpinning;

    public MainPage()
    {
        _services = AppServices.Current;
        InitializeComponent();
        ApplyTtsIcon(InputTtsButton, playing: false);
        ApplyTtsIcon(OutputTtsButton, playing: false);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _tts.MediaEnded += () => DispatcherQueue.TryEnqueue(ResetTtsButtons);
        _tts.MediaFailed += msg => DispatcherQueue.TryEnqueue(() =>
        {
            SetStatus("朗读失败: " + (msg ?? "播放错误"));
            ResetTtsButtons();
        });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loadingUi = true;
        foreach (var (value, label) in Languages)
            FromLangBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        foreach (var (value, label) in Languages)
        {
            if (value == "auto") continue; // 目标语不能是「自动检测」
            ToLangBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        }

        _settings = _services.Store.LoadSettings();
        SelectLang(FromLangBox, _settings.FromLang);
        var toLang = _settings.ToLang is "auto" or "" ? "zh-CHS" : _settings.ToLang;
        SelectLang(ToLangBox, toLang);
        WordCaptureButton.IsChecked = _settings.WordCaptureEnabled;
        PinButton.IsChecked = _settings.PinOnTop;
        UpdateThemeButtonGlyph();
        RefreshToolbarTooltips();
        ClearStatus();
        SyncFavoriteButton();
        _services.ApplyPin(_settings.PinOnTop);
        _services.StatusChanged += OnStatusChanged;
        _services.CaptureCompleted += OnCaptureCompleted;
        _services.WordCaptureChanged += OnWordCaptureChanged;
        _services.WordbookChanged += OnWordbookChanged;
        _loadingUi = false;

    }

    private void OnStatusChanged(string message) => DispatcherQueue.TryEnqueue(() => SetStatus(message));
    private void OnCaptureCompleted(CaptureSessionResult result) => DispatcherQueue.TryEnqueue(() => ApplyCaptureResult(result));
    private void OnWordbookChanged() => DispatcherQueue.TryEnqueue(SyncFavoriteButton);
    private void OnWordCaptureChanged(bool on) => DispatcherQueue.TryEnqueue(() =>
        {
            WordCaptureButton.IsChecked = on;
            ToolTipService.SetToolTip(WordCaptureButton, on ? "划词取词：开" : "划词取词：关");
        });

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _services.StatusChanged -= OnStatusChanged;
        _services.CaptureCompleted -= OnCaptureCompleted;
        _services.WordCaptureChanged -= OnWordCaptureChanged;
        _services.WordbookChanged -= OnWordbookChanged;
        _debounce?.Stop();
        _statusClear?.Stop();
        _translateSeq++;
        _translateCts?.Cancel();
        _phoneticSeq++;
        _tts.Dispose();
    }

    private void SetStatus(string? message, bool autoClear = false)
    {
        _statusClear?.Stop();
        if (string.IsNullOrWhiteSpace(message))
        {
            ClearStatus();
            return;
        }

        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
        if (AppServices.Current.MainWindow is MainWindow win)
            win.SnapToContent();

        // Transient success toasts auto-hide; "翻译中…" stays until ClearStatus.
        var transient = autoClear
            || message.StartsWith("已", StringComparison.Ordinal)
            || message.Contains("已开启", StringComparison.Ordinal)
            || message.Contains("已关闭", StringComparison.Ordinal)
            || message.Contains("已复制", StringComparison.Ordinal)
            || message.Contains("已加入", StringComparison.Ordinal)
            || message.Contains("已移出", StringComparison.Ordinal)
            || message.Contains("已送入", StringComparison.Ordinal)
            || message.Contains("截屏翻译完成", StringComparison.Ordinal);
        if (!transient) return;

        _statusClear ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _statusClear.Tick -= StatusClearTick;
        _statusClear.Tick += StatusClearTick;
        _statusClear.Start();
    }

    private void StatusClearTick(object? sender, object e)
    {
        _statusClear?.Stop();
        ClearStatus();
    }

    private void ClearStatus()
    {
        _statusClear?.Stop();
        StatusText.Text = "";
        StatusText.Visibility = Visibility.Collapsed;
        if (AppServices.Current.MainWindow is MainWindow win)
            win.SnapToContent();
    }

    private static string EngineLabel(TextTranslateEngine engine) => engine switch
    {
        TextTranslateEngine.Llm => "AI 大模型",
        TextTranslateEngine.Offline => "离线",
        _ => "必应",
    };

    private void RefreshToolbarTooltips()
    {
        var s = _services.Store.LoadSettings();
        ToolTipService.SetToolTip(FromLangBox, "源语言（自动检测 = 英汉互译）");
        ToolTipService.SetToolTip(ToLangBox, "目标语言");
        ToolTipService.SetToolTip(SwapLangButton, "交换语言");
        ToolTipService.SetToolTip(WordCaptureButton, s.WordCaptureEnabled ? "划词取词：开" : "划词取词：关");
        ToolTipService.SetToolTip(PinButton, "置顶窗口");
        ToolTipService.SetToolTip(CaptureButton, Tip("截屏翻译", s.Hotkey));
        ToolTipService.SetToolTip(WordbookButton, "生词本");
        ToolTipService.SetToolTip(SettingsButton, "设置");
        UpdateThemeButtonGlyph();
    }

    private static string Tip(string name, string? hotkey)
        => string.IsNullOrWhiteSpace(hotkey) ? name : $"{name}  ({hotkey})";

    private static void SelectLang(ComboBox box, string value)
    {
        for (var i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem item && Equals(item.Tag, value))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static string LangValue(ComboBox box)
        => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";

    private static string LangLabel(ComboBox box)
        => (box.SelectedItem as ComboBoxItem)?.Content as string ?? "";

    private void PersistMainSettings()
    {
        if (_loadingUi) return;
        _settings = _services.Store.Update(s =>
        {
            s.FromLang = LangValue(FromLangBox);
            var to = LangValue(ToLangBox);
            s.ToLang = to is "auto" or "" ? "zh-CHS" : to;
            s.PinOnTop = PinButton.IsChecked == true;
            s.UiTheme = _settings.UiTheme;
        });
        RefreshToolbarTooltips();
    }

    private void OnLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        PersistMainSettings();
        _ = TranslateNowAsync();
    }

    private void OnSwapLang(object sender, RoutedEventArgs e)
    {
        AnimateSwapIcon();
        var from = LangValue(FromLangBox);
        var to = LangValue(ToLangBox);
        if (to == "auto") to = "zh-CHS";

        // 有道同款：源语保持「自动检测」，只翻转偏好目标（中↔英），避免每次丢掉 auto。
        if (from == "auto")
        {
            SelectLang(FromLangBox, "auto");
            if (LangResolve.IsZhFamily(to)) SelectLang(ToLangBox, "en");
            else if (LangResolve.IsEn(to)) SelectLang(ToLangBox, "zh-CHS");
            else SelectLang(ToLangBox, to);
        }
        else
        {
            SelectLang(FromLangBox, to);
            SelectLang(ToLangBox, from);
        }

        _suppressInputTranslate = true;
        (InputBox.Text, OutputBox.Text) = (OutputBox.Text, InputBox.Text);
        _suppressInputTranslate = false;
        (InputPinyinText.Text, OutputPinyinText.Text) = (OutputPinyinText.Text, InputPinyinText.Text);
        InputPinyinText.Visibility = string.IsNullOrWhiteSpace(InputPinyinText.Text) ? Visibility.Collapsed : Visibility.Visible;
        OutputPinyinText.Visibility = string.IsNullOrWhiteSpace(OutputPinyinText.Text) ? Visibility.Collapsed : Visibility.Visible;
        PersistMainSettings();
        _ = TranslateNowAsync();
    }

    private void AnimateSwapIcon()
    {
        if (_swapSpinning) return;
        _swapSpinning = true;
        var anim = new DoubleAnimation
        {
            From = SwapLangRotate.Angle,
            To = SwapLangRotate.Angle + 180,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CircleEase { EasingMode = EasingMode.EaseOut },
        };
        anim.Completed += (_, _) => _swapSpinning = false;
        Storyboard.SetTarget(anim, SwapLangRotate);
        Storyboard.SetTargetProperty(anim, "Angle");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        PersistMainSettings();
        _services.ApplyPin(PinButton.IsChecked == true);
    }

    private void OnThemeToggle(object sender, RoutedEventArgs e)
    {
        _settings.UiTheme = string.Equals(_settings.UiTheme, "dark", StringComparison.OrdinalIgnoreCase)
            ? "light"
            : "dark";
        PersistMainSettings();
        UpdateThemeButtonGlyph();
        if (_services.MainWindow is MainWindow win)
            win.ApplyUiTheme(_settings.UiTheme);
        _services.ApplyToolWindowThemes(_settings.UiTheme);
    }

    private void UpdateThemeButtonGlyph()
    {
        var dark = string.Equals(_settings.UiTheme, "dark", StringComparison.OrdinalIgnoreCase);
        ThemeButton.Content = new FontIcon
        {
            FontFamily = FluentIcons,
            FontSize = 15,
            Glyph = dark ? GlyphSun : GlyphMoon,
        };
        ToolTipService.SetToolTip(ThemeButton, dark ? "切换到浅色主题" : "切换到深色主题");
    }

    private void OnWordCaptureToggle(object sender, RoutedEventArgs e)
    {
        var on = WordCaptureButton.IsChecked == true;
        _settings = _services.Store.Update(s => s.WordCaptureEnabled = on);
        _services.ApplyWordCapture(on);
        ToolTipService.SetToolTip(WordCaptureButton, on ? "划词取词：开" : "划词取词：关");
        SetStatus(on ? "划词取词已开启" : "划词取词已关闭");
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
        => _services.ShowSettingsWindow();

    private void OnWordbookClick(object sender, RoutedEventArgs e) => _services.ShowWordbookWindow();
    private void OnHistoryClick(object sender, RoutedEventArgs e) => _services.ShowHistoryWindow();

    private async void OnSaveWordClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFavorite) return;

        var word = InputBox.Text?.Trim() ?? "";
        var translation = OutputBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(word))
        {
            ApplyFavoriteUi(false);
            SetStatus("先输入或截屏得到原文再收藏");
            return;
        }

        try
        {
            if (SaveWordButton.IsChecked == true)
            {
                await _services.SaveWordAsync(word, translation, _phonetic, _dictLookup);
                if ((InputBox.Text ?? "").Trim() == word)
                {
                    var saved = _services.Wordbook.Contains(word);
                    ApplyFavoriteUi(saved);
                    if (saved) SetStatus("已加入生词本");
                }
            }
            else
            {
                _services.Wordbook.RemoveByWord(word);
                ApplyFavoriteUi(false);
                SetStatus("已移出生词本");
            }
            if (SaveWordButton.IsChecked != true) _services.NotifyWordbookChanged();
        }
        catch (Exception ex)
        {
            ApplyFavoriteUi(_services.Wordbook.Contains(word));
            SetStatus("收藏失败: " + ex.Message);
        }
    }

    private void SyncFavoriteButton()
    {
        var word = InputBox.Text?.Trim() ?? "";
        var on = !string.IsNullOrEmpty(word) && _services.Wordbook.Contains(word);
        ApplyFavoriteUi(on);
    }

    private void ApplyFavoriteUi(bool on)
    {
        _syncingFavorite = true;
        SaveWordButton.IsChecked = on;
        SaveWordIcon.Glyph = on ? GlyphStarFill : GlyphStar;
        ToolTipService.SetToolTip(SaveWordButton, on ? "已收藏 · 再点取消" : "加入生词本");
        _syncingFavorite = false;
    }

    private async void OnCaptureClick(object sender, RoutedEventArgs e)
        => await _services.BeginCaptureAsync(CaptureMode.Translate);

    private void ApplyCaptureResult(CaptureSessionResult result)
    {
        // Only「送入主窗」reaches here; cancel / overlay-browse / OCR-copy are filtered upstream.
        if (!result.ApplyToMain) return;

        // Invalidate in-flight typed translates so they cannot overwrite OCR output.
        var seq = ++_translateSeq;
        _phoneticSeq++;
        _debounce?.Stop();

        var source = result.CopiedText?.Trim() ?? "";
        var target = "";
        if (result.Translation?.Pairs is { Count: > 0 } pairs)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                source = string.Join("\n", pairs
                    .Select(p => p.Source)
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
            }
            target = string.Join("\n", pairs
                .Select(p => p.Target)
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        SetSidePinyin(InputPinyinText, "");
        SetSidePinyin(OutputPinyinText, "");

        _suppressInputTranslate = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(source))
            {
                InputBox.Text = source;
                InputBox.Focus(FocusState.Programmatic);
                _ = RefreshDictAsync(source.Trim(), seq);
            }
            else
            {
                ClearDict();
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                OutputBox.Text = target;
                SetStatus("截屏翻译完成 · 有道 OCR");
            }

            if (AppServices.Current.MainWindow is MainWindow main)
            {
                main.SnapToContent();
                DispatcherQueue.TryEnqueue(() => main.SnapToContent());
            }
        }
        finally
        {
            _suppressInputTranslate = false;
        }
    }

    private async void OnTtsClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var forOutput = Equals(button.Tag, "output");
        var text = (forOutput ? OutputBox.Text : InputBox.Text)?.Trim() ?? "";
        if (string.IsNullOrEmpty(text)) return;

        if (_ttsPlaying)
        {
            var same = ReferenceEquals(_ttsActiveButton, button);
            StopTts();
            if (same) return;
        }

        try
        {
            var uiLang = forOutput ? LangValue(ToLangBox) : LangValue(FromLangBox);
            await _tts.PlayAsync(text, TtsVoiceLang.ResolveLocale(uiLang, text));
            _ttsPlaying = true;
            _ttsActiveButton = button;
            ApplyTtsIcon(InputTtsButton, playing: false);
            ApplyTtsIcon(OutputTtsButton, playing: false);
            ApplyTtsIcon(button, playing: true);
        }
        catch (Exception ex)
        {
            SetStatus("朗读失败: " + ex.Message);
            ResetTtsButtons();
        }
    }

    private void StopTts()
    {
        _tts.Stop();
        ResetTtsButtons();
    }

    private void ResetTtsButtons()
    {
        _ttsPlaying = false;
        _ttsActiveButton = null;
        ApplyTtsIcon(InputTtsButton, playing: false);
        ApplyTtsIcon(OutputTtsButton, playing: false);
    }

    private static void ApplyTtsIcon(Button button, bool playing)
    {
        button.Content = new FontIcon
        {
            FontFamily = FluentIcons,
            FontSize = 16,
            Glyph = playing ? GlyphStop : GlyphVolume,
        };
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        _dictLookup = null;
        _phonetic = "";
        SyncFavoriteButton();
        if (_suppressInputTranslate) return;
        _translateSeq++;
        _phoneticSeq++;
        _debounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _debounce.Tick -= DebounceTick;
        _debounce.Tick += DebounceTick;
        _debounce.Stop();
        _debounce.Start();
    }

    private void DebounceTick(object? sender, object e)
    {
        _debounce?.Stop();
        _ = TranslateNowAsync(force: false);
    }

    private void OnClearInputClick(object sender, RoutedEventArgs e)
    {
        InputBox.Text = "";
        OutputBox.Text = "";
        ClearDict();
        SetSidePinyin(InputPinyinText, "");
        SetSidePinyin(OutputPinyinText, "");
        ClearStatus();
        SyncFavoriteButton();
        InputBox.Focus(FocusState.Programmatic);
        if (AppServices.Current.MainWindow is MainWindow win)
            win.SnapToContent();
    }

    private void OnRefreshTranslateClick(object sender, RoutedEventArgs e)
        => _ = TranslateNowAsync(force: true);

    private async void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        var text = (tag == "output" ? OutputBox.Text : InputBox.Text)?.Trim() ?? "";
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            SetStatus(tag == "output" ? "已复制译文" : "已复制原文");
        }
        catch (Exception ex)
        {
            SetStatus("复制失败: " + ex.Message);
        }
    }

    private async Task TranslateNowAsync(bool force = false)
    {
        _translateCts?.Cancel();
        var seq = ++_translateSeq;
        var text = InputBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(text))
        {
            OutputBox.Text = "";
            ClearDict();
            SetSidePinyin(OutputPinyinText, "");
            ClearStatus();
            return;
        }

        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _translateCts = request;
        _ = RefreshDictAsync(text, seq);
        var engine = EngineLabel(_settings.TextTranslateEngine);
        try
        {
            PersistMainSettings();
            var settings = _services.Store.LoadSettings();
            _settings = settings;
            SetStatus(force ? $"重新翻译中 · {engine}" : $"翻译中 · {engine}");
            var sw = Stopwatch.StartNew();
            var result = await _services.TranslateTextAsync(
                text, LangValue(FromLangBox), LangValue(ToLangBox), settings, request.Token, bypassCache: force);
            sw.Stop();
            if (seq != _translateSeq) return;
            OutputBox.Text = result.TranslatedText;
            _services.RecordHistory(text, result.TranslatedText);

            var pinyin = result.Transliteration?.Trim() ?? "";
            if (string.IsNullOrEmpty(pinyin) && LooksChinese(result.TranslatedText))
            {
                try
                {
                    var dict = await _services.Dict.LookupAsync(result.TranslatedText, _settings);
                    if (seq != _translateSeq) return;
                    pinyin = dict?.Phonetic?.Trim() ?? "";
                }
                catch { /* optional */ }
            }

            if (seq != _translateSeq) return;
            ApplyOutputPinyin(result.TranslatedText, pinyin);
            ClearStatus();
            if (AppServices.Current.MainWindow is MainWindow win)
                win.SnapToContent();
        }
        catch (OperationCanceledException)
        {
            if (seq == _translateSeq) SetStatus("翻译超时，请点击重新翻译重试");
        }
        catch (Exception ex)
        {
            if (seq != _translateSeq) return;
            SetStatus("翻译失败: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_translateCts, request)) _translateCts = null;
        }
    }

    private async Task RefreshDictAsync(string text, int translateSeq)
    {
        var seq = ++_phoneticSeq;
        try
        {
            var hit = await _services.Dict.LookupAsync(text, _settings);
            if (seq != _phoneticSeq || translateSeq != _translateSeq) return;
            ApplyDict(hit);
        }
        catch
        {
            if (seq != _phoneticSeq || translateSeq != _translateSeq) return;
            ClearDict();
        }
    }

    private void ClearDict()
    {
        _dictLookup = null;
        _phonetic = "";
        DictPhoneticText.Text = "";
        DictPhoneticText.Visibility = Visibility.Collapsed;
        SetSidePinyin(InputPinyinText, "");
        DictSenseList.Children.Clear();
        _dictRows.Clear();
        _dictExpanded = false;
        DictExpandButton.Visibility = Visibility.Collapsed;
        DictSenseList.Visibility = Visibility.Collapsed;
        DictPanel.Visibility = Visibility.Collapsed;
        if (AppServices.Current.MainWindow is MainWindow win)
            win.SnapToContent();
    }

    private void ApplyDict(DictLookup? hit)
    {
        if (hit is null)
        {
            ClearDict();
            return;
        }

        _dictLookup = hit;
        _phonetic = hit.Phonetic ?? "";
        var input = InputBox.Text?.Trim() ?? "";
        var inputIsHan = LooksChinese(input);

        // Chinese pinyin under the source pane (短词 ≤8 字); English IPA stays in the dict strip.
        if (inputIsHan && !string.IsNullOrWhiteSpace(_phonetic) && ShouldShowSidePinyin(input))
        {
            DictPhoneticText.Visibility = Visibility.Collapsed;
            SetSidePinyin(InputPinyinText, _phonetic);
        }
        else
        {
            SetSidePinyin(InputPinyinText, "");
            // 长中文不再旁注拼音，字典条也不重复挂整段拼音。
            if (inputIsHan && !ShouldShowSidePinyin(input))
            {
                DictPhoneticText.Text = "";
                DictPhoneticText.Visibility = Visibility.Collapsed;
            }
            else
            {
                DictPhoneticText.Text = _phonetic;
                DictPhoneticText.Visibility = string.IsNullOrWhiteSpace(_phonetic)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        // 有道同款：词性 + 词头/多义；网络释义并入列表，避免只剩一颗「rainbow」芯片。
        var senses = hit.Senses
            .Select(s => new DictSenseRow
            {
                Pos = string.IsNullOrWhiteSpace(s.Pos) ? "" : s.Pos,
                Meaning = s.Meaning,
            })
            .ToList();
        var extra = hit.Alternatives.Where(alt => !hit.Senses.Any(s =>
            s.Meaning.Contains(alt, StringComparison.OrdinalIgnoreCase))).ToList();
        if (extra.Count > 0)
        {
            senses.Add(new DictSenseRow { Pos = "网络", Meaning = string.Join(" / ", extra) });
        }

        _dictRows = senses;
        _dictExpanded = false;
        ShowDictRows();
        DictSenseList.Visibility = senses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        DictPanel.Visibility = senses.Count > 0
            || (!inputIsHan && !string.IsNullOrWhiteSpace(_phonetic))
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (AppServices.Current.MainWindow is MainWindow win)
        {
            win.SnapToContent();
            // One deferred pass after arrange so LaidOutContentHeight second-shrink can run.
            DispatcherQueue.TryEnqueue(() => win.SnapToContent());
        }
    }

    private void ShowDictRows()
    {
        PopulateDictSenses(_dictExpanded ? _dictRows : _dictRows.Take(3).ToList());
        DictExpandButton.Visibility = _dictRows.Count > 3 ? Visibility.Visible : Visibility.Collapsed;
        DictExpandButton.Content = _dictExpanded ? "收起释义" : "展开全部释义";
    }

    private void OnExpandDict(object sender, RoutedEventArgs e)
    {
        _dictExpanded = !_dictExpanded;
        ShowDictRows();
        if (AppServices.Current.MainWindow is MainWindow win) win.SnapToContent();
    }

    private void PopulateDictSenses(IReadOnlyList<DictSenseRow> senses)
    {
        DictSenseList.Children.Clear();
        Brush? accent = null;
        if (Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out var brushObj))
            accent = brushObj as Brush;
        else if (Application.Current.Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out brushObj))
            accent = brushObj as Brush;

        foreach (var s in senses)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pos = new TextBlock
            {
                MinWidth = 36,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Text = s.Pos ?? "",
            };
            if (accent is not null)
                pos.Foreground = accent;
            var meaning = new TextBlock
            {
                FontSize = 14,
                Opacity = 0.9,
                Text = s.Meaning ?? "",
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(meaning, 1);
            row.Children.Add(pos);
            row.Children.Add(meaning);
            DictSenseList.Children.Add(row);
        }
    }

    private void ApplyOutputPinyin(string translated, string transliteration)
    {
        if (!string.IsNullOrWhiteSpace(transliteration)
            && LooksChinese(translated)
            && ShouldShowSidePinyin(translated))
        {
            SetSidePinyin(OutputPinyinText, transliteration.Trim());
            return;
        }

        SetSidePinyin(OutputPinyinText, "");
    }

    private static void SetSidePinyin(TextBlock box, string value)
    {
        box.Text = value ?? "";
        box.Visibility = string.IsNullOrWhiteSpace(box.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>主窗旁注拼音只给短词；超过 8 个汉字不显示。</summary>
    private const int MaxSidePinyinHanChars = 8;

    private static bool ShouldShowSidePinyin(string? hanText)
        => TextScript.CountCjk(hanText) is > 0 and <= MaxSidePinyinHanChars;

    private static bool LooksChinese(string? text) => TextScript.LooksChinese(text); // used for pinyin UI hints

    /// <summary>Laid-out content height after the last arrange (excludes title bar).</summary>
    internal double LaidOutContentHeight => LayoutRoot?.ActualHeight ?? 0;

    // Dict sense row: FontSize 14 + Margin 0,2 top/bottom ≈ 22dip. Do NOT trust ItemsControl.DesiredSize.
    internal const double DictSenseRowHeightDip = 22;

    /// <summary>
    /// Intrinsic page height for SnapToContent.
    /// Fit TextBox/dict heights, pin TextBox.MaxHeight so WinUI cannot inflate DesiredSize,
    /// then measure LayoutRoot. Keep enough height for the full content.
    /// </summary>
    internal double MeasureTightContentHeight(double pageWidthDip)
    {
        FitPanesForSnap(pageWidthDip);
        FitDictListHeight();

        var root = LayoutRoot;
        if (root is null) return 0;

        var analytical = MeasureAnalyticalContentHeight(pageWidthDip);

        var inMax = InputBox.MaxHeight;
        var outMax = OutputBox.MaxHeight;
        InputBox.MaxHeight = InputBox.Height;
        OutputBox.MaxHeight = OutputBox.Height;
        try
        {
            root.InvalidateMeasure();
            root.Measure(new Windows.Foundation.Size(pageWidthDip, double.PositiveInfinity));
            var measured = root.DesiredSize.Height;
            // WinUI can report an inflated DesiredSize for a TextBox before arrange.
            // Accept the measured height only when it is close to the content estimate.
            if (measured > 40 && measured <= analytical + 24)
                return Math.Max(measured, analytical);
            return analytical > 40 ? analytical : measured;
        }
        finally
        {
            InputBox.MaxHeight = inMax > 0 && !double.IsInfinity(inMax) ? inMax : 160;
            OutputBox.MaxHeight = outMax > 0 && !double.IsInfinity(outMax) ? outMax : 160;
        }
    }

    private double MeasureAnalyticalContentHeight(double pageWidthDip)
    {
        var root = LayoutRoot;
        const double sectionSpacing = 10; // Margins on visible sections in MainPage.xaml.
        var innerW = Math.Max(1, pageWidthDip - root.Padding.Left - root.Padding.Right);
        double h = root.Padding.Top + root.Padding.Bottom;

        if (root.Children[0] is FrameworkElement toolbar && toolbar.Visibility == Visibility.Visible)
        {
            toolbar.InvalidateMeasure();
            toolbar.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            h += toolbar.DesiredSize.Height;
        }

        h += sectionSpacing + MeasurePaneRowHeight(innerW);

        if (DictPanel.Visibility == Visibility.Visible)
            h += sectionSpacing + MeasureDictPanelHeight(innerW);

        if (StatusText.Visibility == Visibility.Visible)
        {
            StatusText.InvalidateMeasure();
            StatusText.Measure(new Windows.Foundation.Size(innerW, double.PositiveInfinity));
            h += sectionSpacing + StatusText.DesiredSize.Height;
        }

        return h;
    }

    /// <summary>
    /// Set TextBox Height from a TextBlock probe. Both panes share one height (twin cards).
    /// </summary>
    internal void FitPanesForSnap(double pageWidthDip)
    {
        var colW = Math.Max(80, (pageWidthDip - LayoutRoot.Padding.Left - LayoutRoot.Padding.Right - 10) / 2);
        var wrap = Math.Max(60, colW - 28);
        const double maxH = 160;
        // Short text hugs content; floor only keeps a tap-friendly empty pane.
        double PinyinHeight(TextBlock pinyin)
        {
            if (pinyin.Visibility != Visibility.Visible) return 0;
            pinyin.Measure(new Windows.Foundation.Size(wrap, double.PositiveInfinity));
            return pinyin.DesiredSize.Height + 2;
        }
        var inputPinyin = PinyinHeight(InputPinyinText);
        var outputPinyin = PinyinHeight(OutputPinyinText);
        var inputH = ProbePaneTextHeight(InputBox, wrap, maxH, inputPinyin > 0 ? 24 : 80);
        var outputH = ProbePaneTextHeight(OutputBox, wrap, maxH, outputPinyin > 0 ? 24 : 80);
        var shared = Math.Max(80, Math.Max(inputH + inputPinyin, outputH + outputPinyin));
        InputContentArea.MinHeight = shared;
        OutputContentArea.MinHeight = shared;
        InputBox.Height = inputPinyin > 0 ? inputH : shared;
        OutputBox.Height = outputPinyin > 0 ? outputH : shared;
    }

    private void FitDictListHeight()
    {
        // StackPanel hugs children — never set a fake Height (that left empty card space).
        DictSenseList.ClearValue(HeightProperty);
    }

    private double MeasurePaneRowHeight(double innerW)
        // Both cards share a content height and a bottom-aligned action row.
        => Math.Max(InputContentArea.MinHeight, OutputContentArea.MinHeight) + 2 + 10 + 6 + 4 + 32;

    private double MeasureDictPanelHeight(double innerW)
    {
        // Border 1×2 + Padding 10,10,10,8
        const double border = 2;
        const double padY = 18;
        const double stackSpacing = 6;
        DictHeader.InvalidateMeasure();
        DictHeader.Measure(new Windows.Foundation.Size(innerW - 20, double.PositiveInfinity));
        double h = border + padY + Math.Max(18, DictHeader.DesiredSize.Height);

        if (DictSenseList.Visibility == Visibility.Visible && DictSenseList.Children.Count > 0)
        {
            DictSenseList.InvalidateMeasure();
            DictSenseList.Measure(new Windows.Foundation.Size(innerW - 20, double.PositiveInfinity));
            h += stackSpacing + Math.Max(
                DictSenseList.Children.Count * DictSenseRowHeightDip,
                DictSenseList.DesiredSize.Height);
        }

        if (DictExpandButton.Visibility == Visibility.Visible)
        {
            DictExpandButton.Measure(new Windows.Foundation.Size(innerW - 20, double.PositiveInfinity));
            h += stackSpacing + DictExpandButton.DesiredSize.Height;
        }
        return h;
    }

    private static double ProbePaneTextHeight(
        TextBox box, double wrapWidthDip, double maxHeight, double floor)
    {
        var minH = Math.Max(floor, box.MinHeight > 0 ? box.MinHeight : floor);
        var text = box.Text ?? "";
        if (string.IsNullOrEmpty(text))
            return minH;

        var probe = new TextBlock
        {
            Text = text,
            FontSize = box.FontSize > 0 ? box.FontSize : 15,
            FontFamily = box.FontFamily,
            TextWrapping = TextWrapping.Wrap,
            Width = wrapWidthDip,
        };
        probe.Measure(new Windows.Foundation.Size(wrapWidthDip, double.PositiveInfinity));
        return Math.Clamp(Math.Ceiling(probe.DesiredSize.Height + 6), minH, maxHeight);
    }

}
