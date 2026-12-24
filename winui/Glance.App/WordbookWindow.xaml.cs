using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Glance.App;

public sealed partial class WordbookWindow : Window
{
    private readonly TtsPlayer _tts = new();

    public WordbookWindow()
    {
        InitializeComponent();
        SetTitleBar(AppTitleBar);
        ToolWindow.Configure(this, "生词本", 420, 520);
        Activated += (_, _) => Refresh();
        Closed += (_, _) => _tts.Dispose();
    }

    public void Refresh()
    {
        List<WordbookEntry> entries;
        try { entries = AppServices.Current.Wordbook.Load(); }
        catch (IOException ex)
        {
            WordList.Visibility = Visibility.Collapsed;
            EmptyText.Text = ex.Message;
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        EmptyText.Text = "还没有词条。在翻译窗口点星标收藏。";
        var rows = entries
            .Select(e => new WordbookRow
            {
                Id = e.Id,
                Word = e.Word,
                Phonetic = e.Phonetic ?? "",
                Translation = string.IsNullOrWhiteSpace(e.Translation) ? "（无译文）" : e.Translation,
            })
            .ToList();
        WordList.ItemsSource = rows;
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
        catch (Exception ex)
        {
            AppServices.Current.ReportStatus("朗读失败: " + ex.Message);
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id } || string.IsNullOrEmpty(id)) return;
        try { if (!AppServices.Current.Wordbook.Remove(id)) return; }
        catch (IOException ex) { AppServices.Current.ReportStatus(ex.Message); return; }
        Refresh();
        AppServices.Current.NotifyWordbookChanged();
        AppServices.Current.ReportStatus("已从生词本删除");
    }
}
