using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Glance.App;

public sealed partial class WordbookWindow : Window
{
    private readonly TtsPlayer _tts = new();
    private readonly CancellationTokenSource _backfillCancellation = new();
    private bool _backfillStarted;
    private List<WordbookEntry> _entries = [];

    public WordbookWindow()
    {
        InitializeComponent();
        SetTitleBar(AppTitleBar);
        ToolWindow.Configure(this, "生词本", 420, 520);
        Activated += (_, _) =>
        {
            Refresh();
            if (!_backfillStarted)
            {
                _backfillStarted = true;
                _ = FillMissingSensesAsync(_backfillCancellation.Token);
            }
        };
        Closed += (_, _) => { _backfillCancellation.Cancel(); _tts.Dispose(); };
    }

    private async Task FillMissingSensesAsync(CancellationToken ct)
    {
        try
        {
            var missing = AppServices.Current.Wordbook.Load()
                .Where(e => e.Senses is not { Count: > 0 }).ToList();
            if (missing.Count == 0) return;
            await Task.Run(() => Parallel.ForEachAsync(missing,
                new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct },
                async (entry, token) => { await AppServices.Current.EnrichWordAsync(entry, token); }), ct);
            if (!ct.IsCancellationRequested) Refresh();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException) { }
    }

    public void Refresh()
    {
        try { _entries = AppServices.Current.Wordbook.Load(); }
        catch (IOException ex)
        {
            WordList.Visibility = Visibility.Collapsed;
            EmptyText.Text = ex.Message;
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        Filter();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (WordList is not null && EmptyText is not null) Filter();
    }

    private void Filter()
    {
        var query = WordSearchBox.Text.Trim();
        var rows = _entries
            .Where(e => query.Length == 0 || e.Word.Contains(query, StringComparison.OrdinalIgnoreCase)
                || WordbookStore.FormatSenses(e).Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(e => new WordbookRow
            {
                Id = e.Id,
                Word = e.Word,
                Phonetic = e.Phonetic ?? "",
                Translation = string.IsNullOrWhiteSpace(WordbookStore.FormatSenses(e))
                    ? "（无译文）" : WordbookStore.FormatSenses(e),
            })
            .ToList();
        WordList.ItemsSource = rows;
        EmptyText.Text = query.Length > 0 ? "没有匹配的词条。" : "还没有词条。在翻译窗口点星标收藏。";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WordList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnSpeakClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string word } || string.IsNullOrWhiteSpace(word))
            return;
        try
        {
            await _tts.PlayAsync(word, TtsVoiceLang.ResolveLocale("auto", word));
        }
        catch (Exception)
        {
            AppServices.Current.ReportStatus("朗读失败，请检查网络或音频设备后重试。", isTransient: true);
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id } || string.IsNullOrEmpty(id)) return;
        try { if (!AppServices.Current.Wordbook.Remove(id)) return; }
        catch (IOException ex) { AppServices.Current.ReportStatus(ex.Message); return; }
        Refresh();
        AppServices.Current.NotifyWordbookChanged();
        AppServices.Current.ReportStatus("已从生词本删除", isTransient: true);
    }
}
