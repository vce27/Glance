using Glance.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Glance.App;

public sealed class HistoryRow
{
    public TranslationHistoryEntry? Entry { get; init; }
    public string Source { get; init; } = "";
    public string Target { get; init; } = "";
    public string Time { get; init; } = "";
}

public sealed partial class HistoryWindow : Window
{
    private bool _loading;
    private List<TranslationHistoryEntry> _entries = [];

    public HistoryWindow()
    {
        InitializeComponent();
        SetTitleBar(AppTitleBar);
        ToolWindow.Configure(this, "翻译历史", 460, 540);
    }

    public void Refresh()
    {
        _loading = true;
        try
        {
            SaveSwitch.IsOn = AppServices.Current.Store.LoadSettings().SaveTranslationHistory;
            _entries = AppServices.Current.History.Load();
            Notice.Text = "";
            Filter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
        finally { _loading = false; }
    }

    private void Filter()
    {
        var query = SearchBox.Text.Trim();
        HistoryList.ItemsSource = _entries
            .Where(e => query.Length == 0 || e.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Target.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(e => new HistoryRow { Entry = e, Source = e.Source, Target = e.Target, Time = e.Time.ToLocalTime().ToString("g") })
            .ToList();
        Notice.Text = _entries.Count == 0 ? (SaveSwitch.IsOn ? "暂无记录" : "记录已关闭")
            : HistoryList.Items.Count == 0 ? "没有匹配的记录" : "";
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && HistoryList is not null) Filter();
    }

    private void OnSaveToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            AppServices.Current.Store.Update(s => s.SaveTranslationHistory = SaveSwitch.IsOn);
            Notice.Text = SaveSwitch.IsOn ? "已开启本机记录" : "已关闭记录，已有记录保留";
        }
        catch (IOException ex) { Notice.Text = ex.Message; Refresh(); }
    }

    private async void OnClearClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = AppTitleBar.XamlRoot, Title = "清空翻译历史？",
            Content = "本机保存的历史记录将被删除。", PrimaryButtonText = "清空", CloseButtonText = "取消"
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try { AppServices.Current.History.Clear(); Refresh(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string text }) return;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Notice.Text = "已复制";
        }
        catch (Exception) { Notice.Text = "复制失败，请重试"; }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TranslationHistoryEntry entry }) return;
        var dialog = new ContentDialog
        {
            XamlRoot = AppTitleBar.XamlRoot, Title = "删除这条记录？",
            PrimaryButtonText = "删除", CloseButtonText = "取消"
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try { AppServices.Current.History.Remove(entry); Refresh(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
    }
}
