using System.Runtime.InteropServices;
using Glance.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Glance.App;

public sealed partial class WordCaptureWindow : Window
{
    private const string GlyphStar = "\uE734";
    private const string GlyphStarFill = "\uE735";
    private const string GlyphPin = "\uE840";
    private const string GlyphPinFill = "\uE842";
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x2;
    private const int SwShowNoActivate = 4;

    private readonly TtsPlayer _tts = new();
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(28) };
    private int _lookupSeq;
    private long _shownAtMs;
    private int _openX, _openY;
    private string _speakText = "";
    private string _phonetic = "";
    private string _meaningJoined = "";
    private DictLookup? _lookup;
    private bool _pinned;
    private bool _syncingFavorite;
    private bool _pointerOverPanel;

    public WordCaptureWindow()
    {
        InitializeComponent();
        // No extended title bar — that left a blank dead strip above the chrome.
        ExtendsContentIntoTitleBar = false;
        SystemBackdrop = null;
        try { AppWindow.SetIcon(AppIconLoader.IconPath); } catch { /* optional */ }
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.SetBorderAndTitleBar(false, false);
            p.IsAlwaysOnTop = true;
        }
        AppWindow.IsShownInSwitchers = false;
        try { AppWindow.Title = "Glance 划词"; } catch { /* ignore */ }
        DragRegion.PointerPressed += OnDragPointerPressed;
        HeadwordText.PointerPressed += OnDragPointerPressed;

        // Hovering the panel pauses auto-hide (有道也不会在你看着的时候突然消失).
        RootGrid.PointerEntered += (_, _) =>
        {
            _pointerOverPanel = true;
            _autoHide.Stop();
        };
        RootGrid.PointerExited += (_, _) =>
        {
            _pointerOverPanel = false;
            RestartAutoHide();
        };

        RootGrid.IsTabStop = true;
        RootGrid.KeyDown += OnRootKeyDown;
        // Any keyboard/pointer interaction counts as "user is reading" — reset the timer.
        RootGrid.PointerPressed += (_, _) => RestartAutoHide();

        // Don't hide on Deactivated — clicking 朗读/收藏 often blips activation and
        // would Stop TtsPlayer mid-play. Dismiss via outside click + auto-hide instead.
        _autoHide.Tick += (_, _) =>
        {
            if (!_pinned && !_pointerOverPanel) HideQuiet();
        };

        void OnWordbookChanged() => DispatcherQueue.TryEnqueue(SyncFavoriteUi);
        AppServices.Current.WordbookChanged += OnWordbookChanged;
        Closed += (_, _) =>
        {
            AppServices.Current.WordbookChanged -= OnWordbookChanged;
            _tts.Dispose();
        };
    }

    public void ShowLookup(string text, int screenX, int screenY, DictLookup? prefetched = null)
    {
        var seq = ++_lookupSeq;
        _speakText = text.Trim();
        _phonetic = "";
        _meaningJoined = "";
        _lookup = null;
        _openX = screenX;
        _openY = screenY;
        ResetPin();
        HeadwordText.Text = text;
        ClearPhoneticUi();
        MoreLink.Visibility = Visibility.Collapsed;
        SenseList.ItemsSource = null;
        StatusText.Text = prefetched is null ? "查询中…" : "";
        SyncFavoriteUi();

        _pointerOverPanel = false;
        PositionNear(screenX, screenY);
        ShowWithoutStealingFocus();
        try { RootGrid.Focus(FocusState.Programmatic); } catch { /* ignore */ }

        _shownAtMs = Environment.TickCount64;
        RestartAutoHide();

        if (prefetched is not null)
            ApplyHit(prefetched, seq);
        else
            _ = LookupAsync(text, seq);
    }

    /// <summary>
    /// Keep the user's selection highlight in the source app (有道同理：不抢焦点).
    /// </summary>
    private void ShowWithoutStealingFocus()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
        catch
        {
            try { AppWindow.Show(); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// OCR/终端场景下窗口常常拿不到焦点，Deactivated 不会来——靠全局鼠标按下关闭。
    /// </summary>
    public void DismissIfOutside(int screenX, int screenY)
    {
        if (!AppWindow.IsVisible || _pinned) return;

        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        if (screenX >= pos.X && screenX < pos.X + size.Width
            && screenY >= pos.Y && screenY < pos.Y + size.Height)
            return;

        // Ignore the opening gesture near the release point.
        if (Environment.TickCount64 - _shownAtMs < 450
            && Math.Abs(screenX - _openX) < 36
            && Math.Abs(screenY - _openY) < 36)
            return;

        HideQuiet();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        RestartAutoHide();
        if (e.Key == VirtualKey.Escape)
        {
            HideQuiet();
            e.Handled = true;
            return;
        }

        // Ctrl+C copies the definition (when the panel actually has focus).
        if (e.Key == VirtualKey.C
            && (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
        {
            CopyMeaning();
            e.Handled = true;
        }
    }

    private async Task LookupAsync(string text, int seq)
    {
        try
        {
            var hit = await AppServices.Current.Dict.LookupAsync(
                text, AppServices.Current.Store.LoadSettings());
            if (seq != _lookupSeq) return;
            ApplyHit(hit, seq);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("word lookup failed: " + ex);
            if (seq != _lookupSeq) return;
            StatusText.Text = FriendlyWordError(ex, "查询");
        }
    }

    private void ApplyHit(DictLookup? hit, int seq)
    {
        if (seq != _lookupSeq) return;
        if (hit is null ||
            (hit.Senses.Count == 0 &&
             string.IsNullOrWhiteSpace(hit.Phonetic) &&
             hit.Alternatives.Count == 0))
        {
            StatusText.Text = "未找到释义";
            SyncFavoriteUi();
            return;
        }

        _lookup = hit;
        if (!string.IsNullOrWhiteSpace(hit.Headword))
        {
            HeadwordText.Text = hit.Headword;
            _speakText = hit.Headword;
        }

        _phonetic = hit.Phonetic?.Trim() ?? "";
        ApplyPhoneticUi(hit);

        _meaningJoined = string.Join("；", hit.Senses
            .Select(s => string.IsNullOrWhiteSpace(s.Pos) ? s.Meaning : $"{s.Pos} {s.Meaning}")
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (hit.Alternatives.Count > 0)
        {
            var altJoined = string.Join(" / ", hit.Alternatives.Take(4));
            if (_meaningJoined.Length > 0) _meaningJoined += "；网络 " + altJoined;
            else _meaningJoined = altJoined;
        }

        var rows = new List<DictSenseRow>();
        foreach (var s in hit.Senses.Take(6))
        {
            rows.Add(new DictSenseRow
            {
                Pos = string.IsNullOrWhiteSpace(s.Pos) ? "" : s.Pos.Trim(),
                Meaning = s.Meaning,
            });
        }
        if (hit.Alternatives.Count > 0)
        {
            rows.Add(new DictSenseRow
            {
                Pos = "网络",
                Meaning = string.Join(" / ", hit.Alternatives.Take(5)),
            });
        }
        else if (rows.Count == 0)
        {
            rows.Add(new DictSenseRow { Pos = "", Meaning = "暂无释义" });
        }
        SenseList.ItemsSource = rows;

        MoreLink.Visibility = Visibility.Visible;
        StatusText.Text = "";
        SyncFavoriteUi();
        SnapHeight();
        DispatcherQueue.TryEnqueue(() => SnapHeight());
    }

    private void ClearPhoneticUi()
    {
        PhoneticPanel.Visibility = Visibility.Collapsed;
        UkRow.Visibility = Visibility.Collapsed;
        UsRow.Visibility = Visibility.Collapsed;
        SinglePhoneRow.Visibility = Visibility.Collapsed;
        UkPhoneText.Text = "";
        UsPhoneText.Text = "";
        PhoneticText.Text = "";
    }

    private void ApplyPhoneticUi(DictLookup hit)
    {
        ClearPhoneticUi();
        var uk = hit.UkPhone?.Trim() ?? "";
        var us = hit.UsPhone?.Trim() ?? "";
        var any = false;
        if (uk.Length > 0)
        {
            UkPhoneText.Text = $"/{uk}/";
            UkRow.Visibility = Visibility.Visible;
            any = true;
        }
        if (us.Length > 0)
        {
            UsPhoneText.Text = $"/{us}/";
            UsRow.Visibility = Visibility.Visible;
            any = true;
        }
        if (!any)
        {
            // Still show a speaker even when IPA is missing (有道也能直接读).
            PhoneticText.Text = string.IsNullOrWhiteSpace(hit.Phonetic) ? "" : hit.Phonetic.Trim();
            SinglePhoneRow.Visibility = Visibility.Visible;
            any = true;
        }
        PhoneticPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _pinned = !_pinned;
        PinIcon.Glyph = _pinned ? GlyphPinFill : GlyphPin;
        PinButton.Opacity = _pinned ? 1 : 0.9;
        if (_pinned) _autoHide.Stop();
        else RestartAutoHide();
    }

    private void ResetPin()
    {
        _pinned = false;
        PinIcon.Glyph = GlyphPin;
        PinButton.Opacity = 0.9;
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Buttons / links keep their clicks; chrome + headword start native caption drag.
        if (IsOverChromeButton(e.OriginalSource)) return;
        if (e.Pointer.PointerDeviceType is not (PointerDeviceType.Mouse or PointerDeviceType.Pen))
            return;
        if (!e.GetCurrentPoint((UIElement)sender).Properties.IsLeftButtonPressed) return;

        _autoHide.Stop();
        e.Handled = true;
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            ReleaseCapture();
            // Blocks until the user releases — standard borderless-window drag.
            _ = SendMessage(hwnd, WmNcLButtonDown, HtCaption, 0);
        }
        catch { /* ignore */ }
        RestartAutoHide();
    }

    private static bool IsOverChromeButton(object? source)
    {
        for (var fe = source as DependencyObject; fe is not null; fe = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(fe))
        {
            if (fe is Button or HyperlinkButton) return true;
            if (fe.GetType().Name is "ToggleButton") return true;
        }
        return false;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => CopyMeaning();

    private void CopyMeaning()
    {
        var body = _meaningJoined.Trim();
        if (body.Length == 0) body = _speakText.Trim();
        if (body.Length == 0) return;

        var payload = string.IsNullOrWhiteSpace(_speakText)
            ? body
            : $"{_speakText}\n{body}";
        try
        {
            var data = new DataPackage();
            data.SetText(payload);
            Clipboard.SetContent(data);
            StatusText.Text = "已复制";
            RestartAutoHide();
            var seq = _lookupSeq;
            _ = Task.Delay(1200).ContinueWith(_ =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (seq == _lookupSeq && StatusText.Text == "已复制")
                        StatusText.Text = "";
                });
            });
        }
        catch
        {
            StatusText.Text = "复制失败";
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, int wParam, int lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private const nint HwndTopMost = -1;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_syncingFavorite) return;
        var word = _speakText.Trim();
        if (word.Length == 0)
        {
            ApplyFavoriteGlyphs(false);
            return;
        }

        try
        {
            var on = FavoriteButton.IsChecked == true;
            if (on)
            {
                await AppServices.Current.SaveWordAsync(word, _meaningJoined, _phonetic, _lookup);
                if (_speakText == word) ApplyFavoriteGlyphs(AppServices.Current.Wordbook.Contains(word));
            }
            else
            {
                AppServices.Current.Wordbook.RemoveByWord(word);
                ApplyFavoriteGlyphs(false);
            }
            if (!on) AppServices.Current.NotifyWordbookChanged();
        }
        catch
        {
            ApplyFavoriteGlyphs(AppServices.Current.Wordbook.Contains(word));
        }

        RestartAutoHide();
    }

    private void SyncFavoriteUi()
    {
        var on = !string.IsNullOrWhiteSpace(_speakText)
                 && AppServices.Current.Wordbook.Contains(_speakText);
        ApplyFavoriteGlyphs(on);
    }

    private void ApplyFavoriteGlyphs(bool on)
    {
        _syncingFavorite = true;
        FavoriteButton.IsChecked = on;
        FavoriteIcon.Glyph = on ? GlyphStarFill : GlyphStar;
        _syncingFavorite = false;
    }

    private void OnSpeakHeadClick(object sender, RoutedEventArgs e)
        => Speak(_speakText, type: 2);

    private void OnSpeakUkClick(object sender, RoutedEventArgs e)
        => Speak(_speakText, type: 1);

    private void OnSpeakUsClick(object sender, RoutedEventArgs e)
        => Speak(_speakText, type: 2);

    private async void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var q = _speakText.Trim();
        if (q.Length == 0) return;
        RestartAutoHide();
        var url = "https://www.youdao.com/result?word="
                  + Uri.EscapeDataString(q)
                  + "&lang=en";
        try { await Launcher.LaunchUriAsync(new Uri(url)); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("open youdao web failed: " + ex);
            StatusText.Text = "无法打开有道词典网页，请检查默认浏览器";
        }
    }

    private async void Speak(string text, int type)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        try
        {
            RestartAutoHide();
            await _tts.PlayAsync(text, TtsVoiceLang.ResolveLocale("auto", text), youdaoType: type);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("word speak failed: " + ex);
            StatusText.Text = FriendlyWordError(ex, "朗读");
        }
    }

    /// <summary>划词窗口内的错误文案：统一中文可读提示，不把原始异常抛到界面。</summary>
    private static string FriendlyWordError(Exception ex, string action)
    {
        var msg = (ex.Message ?? "").ToLowerInvariant();
        if (msg.Contains("timeout") || msg.Contains("timed out") || ex is TimeoutException || ex is TaskCanceledException)
            return $"{action}超时，请检查网络后重试";
        if (ex is System.Net.Http.HttpRequestException || msg.Contains("network") || msg.Contains("connection"))
            return $"{action}失败，请检查网络或代理";
        if (msg.Contains("audio") || msg.Contains("voice") || msg.Contains("media"))
            return $"{action}失败，请检查音频设备";
        return $"{action}失败，请稍后重试";
    }

    private void RestartAutoHide()
    {
        _autoHide.Stop();
        if (!_pinned && !_pointerOverPanel) _autoHide.Start();
    }

    private double RasterScale()
    {
        try
        {
            if (Content is FrameworkElement { XamlRoot: { } xr } && xr.RasterizationScale > 0)
                return xr.RasterizationScale;
        }
        catch { /* ignore */ }
        return 1.0;
    }

    private void PositionNear(int screenX, int screenY)
    {
        var scale = RasterScale();
        var w = (int)Math.Ceiling(320 * scale);
        var h = (int)Math.Ceiling(200 * scale);
        // Below-right of selection — don't cover the highlighted word.
        var x = screenX + (int)Math.Round(20 * scale);
        var y = screenY + (int)Math.Round(32 * scale);
        try
        {
            var area = DisplayArea.GetFromPoint(new PointInt32(screenX, screenY), DisplayAreaFallback.Nearest)
                .WorkArea;
            if (x + w > area.X + area.Width) x = screenX - w - (int)Math.Round(12 * scale);
            if (y + h > area.Y + area.Height) y = screenY - h - (int)Math.Round(12 * scale);
            x = Math.Max(area.X, x);
            y = Math.Max(area.Y, y);
        }
        catch { /* ignore */ }

        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }

    private void SnapHeight()
    {
        if (Content is not FrameworkElement root) return;
        var scale = RasterScale();
        root.UpdateLayout();
        root.Measure(new Windows.Foundation.Size(320, 900));
        var dipH = Math.Clamp(root.DesiredSize.Height + 4, 96, 380);
        var h = (int)Math.Ceiling(dipH * scale);
        var w = (int)Math.Ceiling(320 * scale);
        var pos = AppWindow.Position;
        AppWindow.MoveAndResize(new RectInt32(pos.X, pos.Y, w, h));
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => HideQuiet();

    public void HideQuiet()
    {
        _lookupSeq++; // invalidate in-flight lookup
        _autoHide.Stop();
        ResetPin();
        try { _tts.Stop(); } catch { /* ignore */ }
        try { AppWindow.Hide(); } catch { /* ignore */ }
    }
}
