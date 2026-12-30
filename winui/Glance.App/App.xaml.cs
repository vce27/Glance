using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Glance.App;

public partial class App : Application
{
    private readonly AppServices _services = new();
    private MainWindow? _window;

    public App()
    {
        // Application.RequestedTheme may only be set before windows exist.
        // Load theme early so we set it once here — never again after launch.
        try
        {
            var theme = _services.Store.LoadSettings().UiTheme;
            RequestedTheme = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase)
                ? ApplicationTheme.Dark
                : ApplicationTheme.Light;
        }
        catch
        {
            RequestedTheme = ApplicationTheme.Light;
        }

        InitializeComponent();

        UnhandledException += (_, e) =>
        {
            Debug.WriteLine("Unhandled: " + e.Exception);
            try
            {
                // Keep logs next to settings (%APPDATA%\com.harukaon.glance\logs) — one place to look.
                var log = Path.Combine(_services.Store.BaseDir, "logs", "crash.log");
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.AppendAllText(log, $"[{DateTime.Now:o}] {e.Exception}\n\n");
            }
            catch { /* ignore */ }
            e.Handled = false;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { LaunchMainWindow(); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            MessageBoxW(IntPtr.Zero, "Glance 启动失败，请检查安装文件并重试。\n" + ex.Message, "Glance", 0x10);
            _services.ReleaseSingleInstance();
            Exit();
        }
    }

    private void LaunchMainWindow()
    {
        if (!_services.TryTakeSingleInstance())
        {
            AppServices.SignalExistingInstance();
            Exit();
            return;
        }

        var startMinimized = AppServices.ShouldStartMinimized(Environment.GetCommandLineArgs());

        var settings = _services.Store.LoadSettings();
        if (settings.AutoCheckUpdates)
        {
            var preparedVersion = _services.Updates.PreparedStartupVersion;
            if (preparedVersion is not null)
            {
                // Only announce after confirming a prepared update exists, and never at
                // login/autostart (`--minimized`) where a modal would stall startup.
                if (!startMinimized)
                {
                    MessageBoxW(IntPtr.Zero,
                        $"已下载新版本 {preparedVersion}，正在安装更新，程序将自动重启。",
                        "Glance 正在更新", 0x40);
                }
                if (_services.Updates.ApplyOnStartupIfReady())
                {
                    _services.ReleaseSingleInstance();
                    Exit();
                    return;
                }
            }
        }
        _window = new MainWindow();
        _services.InitializeShell(_window, startMinimized);
        _window.ApplyUiTheme(settings.UiTheme);
        if (!startMinimized)
            _window.Activate();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
}
