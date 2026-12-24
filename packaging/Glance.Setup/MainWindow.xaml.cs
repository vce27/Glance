using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Glance.Setup;

public sealed partial class MainWindow : Window
{
    private enum Phase { Welcome, Working, Done, Failed }

    private string _installDir = InstallerService.DefaultInstallDir;
    private Phase _phase = Phase.Welcome;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        try
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(520, 400));
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
                AppWindow.SetIcon(iconPath);
        }
        catch { /* optional */ }

        var ver = $"版本 {InstallerService.AppVersion}";
        VersionText.Text = ver;
        DoneVersionText.Text = ver;
        PathText.Text = _installDir;

        var note = InstallerService.PayloadSizeLabel();
        FooterNote.Text = string.IsNullOrEmpty(note)
            ? "仅为当前用户安装，无需管理员权限"
            : note;

        LoadIcons();
        ShowPhase(Phase.Welcome);

        if (!InstallerService.HasPayload())
        {
            FooterNote.Text = "开发构建：未嵌入 Velopack 载荷（CI 发布包才可安装）";
            PrimaryButton.IsEnabled = false;
        }
    }

    private void LoadIcons()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (!File.Exists(path)) return;
            // ICO via BitmapImage works for many WinUI hosts; fall back silently.
            var bmp = new BitmapImage(new Uri(path));
            AppIconImage.Source = bmp;
            DoneIconImage.Source = bmp;
        }
        catch { /* ignore */ }
    }

    private void ShowPhase(Phase phase)
    {
        _phase = phase;
        WelcomePanel.Visibility = phase == Phase.Welcome ? Visibility.Visible : Visibility.Collapsed;
        WorkingPanel.Visibility = phase == Phase.Working ? Visibility.Visible : Visibility.Collapsed;
        DonePanel.Visibility = phase is Phase.Done or Phase.Failed ? Visibility.Visible : Visibility.Collapsed;

        ErrorText.Visibility = phase == Phase.Failed ? Visibility.Visible : Visibility.Collapsed;

        PrimaryButton.Content = phase switch
        {
            Phase.Welcome => "安装",
            Phase.Working => "安装中…",
            Phase.Done => "启动 Glance",
            Phase.Failed => "关闭",
            _ => "安装",
        };
        PrimaryButton.IsEnabled = phase != Phase.Working && (phase != Phase.Welcome || InstallerService.HasPayload());
        FooterNote.Visibility = phase == Phase.Welcome ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnChangePath(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        _installDir = string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path)), "Glance", StringComparison.OrdinalIgnoreCase)
            ? folder.Path : Path.Combine(folder.Path, "Glance");
        PathText.Text = _installDir;
    }

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        if (_phase == Phase.Done)
        {
            InstallerService.LaunchApp(_installDir);
            Close();
            return;
        }

        if (_phase == Phase.Failed)
        {
            Close();
            return;
        }

        if (_phase != Phase.Welcome) return;

        _busy = true;
        ShowPhase(Phase.Working);
        var desktop = DesktopShortcutBox.IsChecked == true;
        var progress = new Progress<string>(msg => WorkingDetail.Text = msg);

        try
        {
            await Task.Run(() => InstallerService.RunAsync(_installDir, desktop, progress, CancellationToken.None));
            ShowPhase(Phase.Done);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ShowPhase(Phase.Failed);
        }
        finally
        {
            _busy = false;
        }
    }
}
