using Glance.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Glance.App;

public sealed partial class WordCaptureWindow : Window
{
    private const string GlyphStar = "\uE734";
    private const string GlyphStarFill = "\uE735";

    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(8) };
    private int _lookupSeq;
    private long _shownAtMs;
    private int _openX, _openY;
    private string _speakText = "";
    private string _phonetic = "";
    private string _meaningJoined = "";
    private bool _pinned;
    private bool _syncingFavorite;

    public WordCaptureWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        // Opaque float — Mica/Acrylic lets terminal text bleed through as "残留".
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
        Activated += (_, args) =>
        {
            // 有道：未钉住时失焦关闭；钉住则保持。
            if (!_pinned && args.WindowActivationState == WindowActivationState.Deactivated)
                HideQuiet();
        };
        _autoHide.Tick += (_, _) =>
        {
            if (!_pinned) HideQuiet();
        };
        Closed += (_, _) =>
        {
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
        };
    }

    public void ShowLookup(string text, int screenX, int screenY)
    {
        var seq = ++_lookupSeq;
        _speakText = text.Trim();
        _phonetic = "";
        _meaningJoined = "";
        _openX = screenX;
        _openY = screenY;
        ResetPin();
        HeadwordText.Text = text;
        PhoneticText.Text = "";
        PhoneticRow.Visibility = Visibility.Collapsed;
        HeadActionsRow.Visibility = Visibility.Collapsed;
        AltText.Visibility = Visibility.Collapsed;
        SenseList.ItemsSource = null;
        StatusText.Text = "查询中…";
        SyncFavoriteUi();

        PositionNear(screenX, screenY);
        try { AppWindow.Show(); } catch { /* ignore */ }
        try { Activate(); } catch { /* OCR path often cannot steal focus */ }

        _shownAtMs = Environment.TickCount64;
        RestartAutoHide();

        _ = LookupAsync(text, seq);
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

        // Ignore only the opening gesture near the release point — not every click for 450ms.
        if (Environment.TickCount64 - _shownAtMs < 300
            && Math.Abs(screenX - _openX) < 24
            && Math.Abs(screenY - _openY) < 24)
            return;

        HideQuiet();
    }

    private async Task LookupAsync(string text, int seq)
    {
        try
        {
            var hit = await AppServices.Current.Dict.LookupAsync(text);
            if (seq != _lookupSeq) return;
            if (hit is null ||
                (hit.Senses.Count == 0 &&
                 string.IsNullOrWhiteSpace(hit.Phonetic) &&
                 hit.Alternatives.Count == 0))
            {
                StatusText.Text = "未找到释义";
                HeadActionsRow.Visibility = Visibility.Visible;
                SyncFavoriteUi();
                return;
            }

            if (!string.IsNullOrWhiteSpace(hit.Headword))
            {
                HeadwordText.Text = hit.Headword;
                _speakText = hit.Headword;
            }

            _phonetic = hit.Phonetic?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(_phonetic))
            {
                PhoneticText.Text = _phonetic;
                PhoneticRow.Visibility = Visibility.Visible;
                HeadActionsRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                PhoneticRow.Visibility = Visibility.Collapsed;
                HeadActionsRow.Visibility = Visibility.Visible;
            }

            _meaningJoined = string.Join("；", hit.Senses
                .Select(s => string.IsNullOrWhiteSpace(s.Pos) ? s.Meaning : $"[{s.Pos}] {s.Meaning}")
                .Where(s => !string.IsNullOrWhiteSpace(s)));

            if (hit.Senses.Count > 0)
            {
                SenseList.ItemsSource = hit.Senses
                    .Take(6)
                    .Select(s => new DictSenseRow
                    {
                        Pos = string.IsNullOrWhiteSpace(s.Pos) ? "" : $"[{s.Pos}]",
                        Meaning = s.Meaning,
                        SpeakText = _speakText,
                    })
                    .ToList();
            }
            else if (hit.Alternatives.Count > 0)
            {
                SenseList.ItemsSource = hit.Alternatives
                    .Take(4)
                    .Select(a => new DictSenseRow { Pos = "", Meaning = a, SpeakText = _speakText })
                    .ToList();
            }

            if (hit.Alternatives.Count > 0 && hit.Senses.Count > 0)
            {
                AltText.Text = "网络  " + string.Join(" / ", hit.Alternatives.Take(4));
                AltText.Visibility = Visibility.Visible;
            }

            StatusText.Text = "";
            SyncFavoriteUi();
            DispatcherQueue.TryEnqueue(() => SnapHeight());
        }
        catch (Exception ex)
        {
            if (seq != _lookupSeq) return;
            StatusText.Text = "查询失败: " + ex.Message;
            HeadActionsRow.Visibility = Visibility.Visible;
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _pinned = PinButton.IsChecked == true;
        if (_pinned) _autoHide.Stop();
        else RestartAutoHide();
    }

    private void ResetPin()
    {
        _pinned = false;
        PinButton.IsChecked = false;
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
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
            var on = FavoriteButton.IsChecked == true || FavoriteButtonAlt.IsChecked == true;
            if (on)
            {
                AppServices.Current.Wordbook.Upsert(word, _meaningJoined, _phonetic);
                ApplyFavoriteGlyphs(true);
            }
            else
            {
                AppServices.Current.Wordbook.RemoveByWord(word);
                ApplyFavoriteGlyphs(false);
            }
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
        FavoriteButtonAlt.IsChecked = on;
        FavoriteIcon.Glyph = on ? GlyphStarFill : GlyphStar;
        FavoriteIconAlt.Glyph = on ? GlyphStarFill : GlyphStar;
        _syncingFavorite = false;
    }

    private void OnSpeakHeadClick(object sender, RoutedEventArgs e)
        => Speak(_speakText);

    private void OnSpeakSenseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && !string.IsNullOrWhiteSpace(tag))
            Speak(tag);
        else
            Speak(_speakText);
    }

    private void Speak(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        try
        {
            RestartAutoHide();
            _player.Source = MediaSource.CreateFromUri(YoudaoVoice.UriFor(text));
            _player.Play();
        }
        catch (Exception ex)
        {
            StatusText.Text = "朗读失败: " + ex.Message;
        }
    }

    private void RestartAutoHide()
    {
        _autoHide.Stop();
        if (!_pinned) _autoHide.Start();
    }

    private void PositionNear(int screenX, int screenY)
    {
        const int w = 340;
        const int h = 220;
        var x = screenX + 12;
        var y = screenY + 16;
        try
        {
            var area = DisplayArea.GetFromPoint(new PointInt32(screenX, screenY), DisplayAreaFallback.Nearest)
                .WorkArea;
            if (x + w > area.X + area.Width) x = screenX - w - 12;
            if (y + h > area.Y + area.Height) y = screenY - h - 12;
            x = Math.Max(area.X, x);
            y = Math.Max(area.Y, y);
        }
        catch { /* ignore */ }

        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }

    private void SnapHeight()
    {
        if (Content is not FrameworkElement root) return;
        root.Measure(new Windows.Foundation.Size(340, 800));
        var h = (int)Math.Ceiling(Math.Clamp(root.DesiredSize.Height + 8, 120, 420));
        var pos = AppWindow.Position;
        AppWindow.MoveAndResize(new RectInt32(pos.X, pos.Y, 340, h));
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => HideQuiet();

    public void HideQuiet()
    {
        _lookupSeq++; // invalidate in-flight lookup
        _autoHide.Stop();
        ResetPin();
        try { _player.Pause(); } catch { /* ignore */ }
        try { AppWindow.Hide(); } catch { /* ignore */ }
    }
}
