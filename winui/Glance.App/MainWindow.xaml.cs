using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Glance.App;

public sealed partial class MainWindow : Window
{
    private bool _allowClose;
    private const double FallbackWidthDip = 560;

    public MainWindow()
    {
        InitializeComponent();

        Title = "Glance";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        try { AppWindow.SetIcon(AppIconLoader.IconPath); } catch { /* optional */ }

        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };

        RootFrame.Navigate(typeof(MainPage));
        ToolWindow.ApplyCaptionColors(this, ElementTheme.Light);
        if (Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => ToolWindow.ApplyCaptionColors(this, root.ActualTheme);
            root.Loaded += (_, _) => SnapToContent(forceCompactWidth: true);
        }

        AppWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            AppServices.Current.HideMainWindow();
        };
    }

    /// <summary>
    /// Runtime theme switch: only FrameworkElement.RequestedTheme.
    /// Never touch Application.RequestedTheme after launch (throws 0x80131515).
    /// </summary>
    public void ApplyUiTheme(string? theme)
    {
        var elementTheme = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase)
            ? ElementTheme.Dark
            : ElementTheme.Light;
        if (Content is FrameworkElement root)
            root.RequestedTheme = elementTheme;
        if (RootFrame.Content is FrameworkElement page)
            page.RequestedTheme = elementTheme;
        ToolWindow.ApplyCaptionColors(this, elementTheme);
        AppServices.Current.ApplyToolWindowThemes(theme);
    }

    /// <summary>
    /// Size the HWND client area to the laid-out content height (DPI-aware).
    /// </summary>
    public void SnapToContent(bool forceCompactWidth = false)
    {
        if (Content is not FrameworkElement root) return;
        var scale = root.XamlRoot?.RasterizationScale ?? 1.0;

        var compactW = (int)Math.Ceiling(FallbackWidthDip * scale);
        var widthPx = forceCompactWidth || AppWindow.ClientSize.Width <= 0
            ? compactW
            : AppWindow.ClientSize.Width;
        // First launch often inherits a huge WinUI default width — clamp back to compact.
        if (widthPx > compactW * 1.35)
            widthPx = compactW;
        var widthDip = widthPx / scale;

        root.UpdateLayout();
        root.InvalidateMeasure();
        root.Measure(new Size(widthDip, double.PositiveInfinity));
        var heightDip = root.DesiredSize.Height;
        if (heightDip <= 0) return;

        var w = Math.Max(480, widthPx);
        var h = Math.Max(200, (int)Math.Ceiling(heightDip * scale));
        try
        {
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(w, h));
        }
        catch
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
        }
    }

    public void AllowClose() => _allowClose = true;
}
