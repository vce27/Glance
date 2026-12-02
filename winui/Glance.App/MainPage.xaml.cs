using System.Diagnostics;
using Glance.Capture;
using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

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
    /// <summary>Text to speak for this row (usually the English headword).</summary>
    public string SpeakText { get; init; } = "";
    public bool CanSpeak => !string.IsNullOrWhiteSpace(SpeakText);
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

    private static readonly Dictionary<string, string> TtsLangMap = new()
    {
        ["zh-CHS"] = "zh-CN",
        ["zh-CN"] = "zh-CN",
        ["zh-CHT"] = "zh-TW",
        ["zh-TW"] = "zh-TW",
        ["en"] = "en-US",
        ["ja"] = "ja-JP",
        ["ko"] = "ko-KR",
        ["fr"] = "fr-FR",
        ["de"] = "de-DE",
        ["ru"] = "ru-RU",
        ["es"] = "es-ES",
    };

    private static readonly FontFamily FluentIcons = new("Segoe Fluent Icons");
    private const string GlyphVolume = "\uE767";
    private const string GlyphStop = "\uE71A";
    private const string GlyphSun = "\uE706";
    private const string GlyphMoon = "\uE708";
    private const string GlyphStar = "\uE734";
    private const string GlyphStarFill = "\uE735";

    private readonly AppServices _services;
    private readonly SpeechSynthesizer _synth = new();
    private readonly MediaPlayer _mediaPlayer = new();
    private TranslatorSettings _settings = new();
    private int _translateSeq;
    private DispatcherTimer? _debounce;
    private DispatcherTimer? _statusClear;
    private bool _loadingUi;
    private bool _syncingFavorite;
    private bool _suppressInputTranslate;
    private bool _ttsPlaying;
    private Button? _ttsActiveButton;
    private string _phonetic = "";
    private int _phoneticSeq;
    private bool _swapSpinning;

    public MainPage()
    {
        _services = AppServices.Current;
        InitializeComponent();
        ApplyTtsIcon(InputTtsButton, playing: false);
        ApplyTtsIcon(OutputTtsButton, playing: false);
        Loaded += OnLoaded;
        _mediaPlayer.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(ResetTtsButtons);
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
        _services.StatusChanged += msg => DispatcherQueue.TryEnqueue(() => SetStatus(msg));
        _services.CaptureCompleted += result => DispatcherQueue.TryEnqueue(() => ApplyCaptureResult(result));
        _services.WordCaptureChanged += on => DispatcherQueue.TryEnqueue(() =>
        {
            WordCaptureButton.IsChecked = on;
            ToolTipService.SetToolTip(WordCaptureButton, on ? "划词取词：开" : "划词取词：关");
        });
        _services.WordbookChanged += () => DispatcherQueue.TryEnqueue(SyncFavoriteButton);
        _loadingUi = false;

        if (_settings.AutoCheckUpdates)
            _ = AutoCheckUpdatesAsync();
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

        // Transient success toasts — don't keep the window tall.
        var transient = autoClear
            || message.StartsWith("已", StringComparison.Ordinal)
            || message.Contains("已开启", StringComparison.Ordinal)
            || message.Contains("已关闭", StringComparison.Ordinal)
            || message.Contains("已复制", StringComparison.Ordinal)
            || message.Contains("已加入", StringComparison.Ordinal)
            || message.Contains("已移出", StringComparison.Ordinal)
            || message.Contains("已送入", StringComparison.Ordinal);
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
        _ => "必应",
    };

    private void RefreshToolbarTooltips()
    {
        var s = _services.Store.LoadSettings();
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
        PersistMainSettings();
        _ = TranslateNowAsync();
    }

    private void OnSwapLang(object sender, RoutedEventArgs e)
    {
        AnimateSwapIcon();
        var from = LangValue(FromLangBox);
        var to = LangValue(ToLangBox);
        // auto → infer from current input so we don't always collapse to English.
        if (from == "auto")
        {
            var sample = InputBox.Text?.Trim() ?? "";
            from = LooksChinese(sample) ? "zh-CHS" : "en";
        }
        // Target list has no auto — if somehow swapped into From, keep a real code.
        if (to == "auto") to = "zh-CHS";
        SelectLang(FromLangBox, to);
        SelectLang(ToLangBox, from == "auto" ? "en" : from);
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
    {
        _services.ShowSettingsWindow();
        // Settings may change hotkeys/engine — refresh next tick after store writes.
        DispatcherQueue.TryEnqueue(() =>
        {
            _settings = _services.Store.LoadSettings();
            WordCaptureButton.IsChecked = _settings.WordCaptureEnabled;
            RefreshToolbarTooltips();
            ClearStatus();
        });
    }

    private void OnWordbookClick(object sender, RoutedEventArgs e) => _services.ShowWordbookWindow();

    private void OnSaveWordClick(object sender, RoutedEventArgs e)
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
                _services.Wordbook.Upsert(word, translation, _phonetic);
                ApplyFavoriteUi(true);
                SetStatus("已加入生词本");
            }
            else
            {
                _services.Wordbook.RemoveByWord(word);
                ApplyFavoriteUi(false);
                SetStatus("已移出生词本");
            }
            _services.NotifyWordbookChanged();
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

    private async Task AutoCheckUpdatesAsync()
    {
        var outcome = await _services.Updates.CheckAsync();
        if (outcome.Kind != UpdateCheckKind.UpdateAvailable)
            return;

        _services.ReportStatus($"发现新版本 v{outcome.RemoteVersion}，正在后台下载…");
        _services.Updates.StateChanged += OnUpdateDownloadState;
    }

    private void OnUpdateDownloadState()
    {
        var u = _services.Updates;
        if (u.IsDownloadReady)
        {
            _services.Updates.StateChanged -= OnUpdateDownloadState;
            _services.ReportStatus($"新版本 v{u.LastCheck?.RemoteVersion} 已下载，打开设置点「安装并重启」");
        }
        else if (!string.IsNullOrWhiteSpace(u.DownloadError))
        {
            _services.Updates.StateChanged -= OnUpdateDownloadState;
            _services.ReportStatus($"更新下载失败，可在设置里手动下载安装包");
        }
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
            // Short phrases: Youdao dictvoice (same as 有道划词). Long text: local SAPI.
            if (text.Length <= 60)
            {
                _mediaPlayer.Source = MediaSource.CreateFromUri(YoudaoVoice.UriFor(text));
            }
            else
            {
                var langKey = forOutput ? LangValue(ToLangBox) : LangValue(FromLangBox);
                if (langKey == "auto") langKey = LooksChinese(text) ? "zh-CHS" : "en";
                var voiceLang = TtsLangMap.GetValueOrDefault(langKey, "zh-CN");
                TrySelectVoice(voiceLang);
                var stream = await _synth.SynthesizeTextToStreamAsync(text);
                _mediaPlayer.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            }

            _mediaPlayer.Play();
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

    private void TrySelectVoice(string voiceLang)
    {
        try
        {
            var voice = SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => v.Language.StartsWith(voiceLang, StringComparison.OrdinalIgnoreCase))
                ?? SpeechSynthesizer.AllVoices
                    .FirstOrDefault(v => v.Language.StartsWith(voiceLang.Split('-')[0], StringComparison.OrdinalIgnoreCase));
            if (voice is not null)
                _synth.Voice = voice;
        }
        catch { /* keep default */ }
    }

    private void StopTts()
    {
        _mediaPlayer.Pause();
        _mediaPlayer.Source = null;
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
            FontSize = 13,
            Glyph = playing ? GlyphStop : GlyphVolume,
        };
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        SyncFavoriteButton();
        if (_suppressInputTranslate) return;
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
        var text = InputBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(text))
        {
            OutputBox.Text = "";
            ClearDict();
            SetSidePinyin(OutputPinyinText, "");
            ClearStatus();
            return;
        }

        var seq = ++_translateSeq;
        _ = RefreshDictAsync(text, seq);
        var engine = EngineLabel(_settings.TextTranslateEngine);
        try
        {
            PersistMainSettings();
            var settings = _services.Store.LoadSettings();
            _settings = settings;
            SetStatus(force ? $"重新翻译中 · {engine}" : $"翻译中 · {engine}");
            var sw = Stopwatch.StartNew();
            var result = await _services.Translator.TranslateAsync(
                text, LangValue(FromLangBox), LangValue(ToLangBox), settings);
            sw.Stop();
            if (seq != _translateSeq) return;
            OutputBox.Text = result.TranslatedText;

            var pinyin = result.Transliteration?.Trim() ?? "";
            if (string.IsNullOrEmpty(pinyin) && LooksChinese(result.TranslatedText))
            {
                try
                {
                    var dict = await _services.Dict.LookupAsync(result.TranslatedText);
                    if (seq != _translateSeq) return;
                    pinyin = dict?.Phonetic?.Trim() ?? "";
                }
                catch { /* optional */ }
            }

            if (seq != _translateSeq) return;
            ApplyOutputPinyin(result.TranslatedText, pinyin);
            ClearStatus();
        }
        catch (Exception ex)
        {
            if (seq != _translateSeq) return;
            SetStatus("翻译失败: " + ex.Message);
        }
    }

    private async Task RefreshDictAsync(string text, int translateSeq)
    {
        var seq = ++_phoneticSeq;
        try
        {
            var hit = await _services.Dict.LookupAsync(text);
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
        _phonetic = "";
        DictPhoneticText.Text = "";
        DictPhoneticText.Visibility = Visibility.Collapsed;
        SetSidePinyin(InputPinyinText, "");
        DictSenseList.ItemsSource = null;
        DictSenseList.Visibility = Visibility.Collapsed;
        DictAltList.Children.Clear();
        DictAltBlock.Visibility = Visibility.Collapsed;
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

        _phonetic = hit.Phonetic ?? "";
        var input = InputBox.Text?.Trim() ?? "";
        var inputIsHan = LooksChinese(input);

        // Chinese pinyin under the source pane; English IPA stays in the compact dict strip.
        if (inputIsHan && !string.IsNullOrWhiteSpace(_phonetic))
        {
            DictPhoneticText.Visibility = Visibility.Collapsed;
            SetSidePinyin(InputPinyinText, _phonetic);
        }
        else
        {
            SetSidePinyin(InputPinyinText, "");
            DictPhoneticText.Text = _phonetic;
            DictPhoneticText.Visibility = string.IsNullOrWhiteSpace(_phonetic)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        var senses = hit.Senses
            .Select(s => new DictSenseRow
            {
                Pos = string.IsNullOrWhiteSpace(s.Pos) ? "" : s.Pos,
                Meaning = s.Meaning,
            })
            .ToList();
        DictSenseList.ItemsSource = senses;
        DictSenseList.Visibility = senses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Prefer short POS glosses (Bing-style); only show alt chips when there are no senses.
        DictAltList.Children.Clear();
        var showAlts = senses.Count == 0 && hit.Alternatives.Count > 0;
        if (showAlts)
        {
            foreach (var alt in hit.Alternatives.Take(5))
            {
                var btn = new Button
                {
                    Content = alt,
                    Tag = alt,
                    Padding = new Thickness(8, 2, 8, 2),
                    MinHeight = 0,
                    FontSize = 12,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                };
                btn.Click += OnDictAltClick;
                DictAltList.Children.Add(btn);
            }
        }

        DictAltTitle.Text = string.IsNullOrWhiteSpace(input) ? "其他表达" : $"其他表达  {input}";
        DictAltBlock.Visibility = showAlts ? Visibility.Visible : Visibility.Collapsed;

        DictPanel.Visibility = senses.Count > 0 || showAlts
            || (!inputIsHan && !string.IsNullOrWhiteSpace(_phonetic))
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (AppServices.Current.MainWindow is MainWindow win)
            win.SnapToContent();
    }

    private void ApplyOutputPinyin(string translated, string transliteration)
    {
        if (!string.IsNullOrWhiteSpace(transliteration) && LooksChinese(translated))
        {
            SetSidePinyin(OutputPinyinText, transliteration.Trim());
            return;
        }

        if (!LooksChinese(translated))
            SetSidePinyin(OutputPinyinText, "");
    }

    private static void SetSidePinyin(TextBlock box, string value)
    {
        box.Text = value ?? "";
        box.Visibility = string.IsNullOrWhiteSpace(box.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool LooksChinese(string? text) => TextScript.LooksChinese(text);

    private void OnDictAltClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string alt } || string.IsNullOrWhiteSpace(alt))
            return;
        OutputBox.Text = alt;
        if (LooksChinese(alt) && !string.IsNullOrWhiteSpace(_phonetic) && !LooksChinese(InputBox.Text))
            SetSidePinyin(OutputPinyinText, _phonetic);
        else if (!LooksChinese(alt))
            SetSidePinyin(OutputPinyinText, "");
    }
}
