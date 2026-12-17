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
        AppTitleBar.BackRequested += (_, _) => NavigateHome();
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
    /// Measures TitleBar + MainPage separately — never the already-stretched window root
    /// (that DesiredSize sticks to the old tall client and cannot shrink).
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

        // Prefer laid-out ActualHeight once available — DesiredSize under a tall constraint
        // can overshoot and leave empty client area under the page.
        var titleH = AppTitleBar.ActualHeight > 1
            ? AppTitleBar.ActualHeight
            : AppTitleBar.DesiredSize.Height;
        if (titleH < 1)
        {
            AppTitleBar.InvalidateMeasure();
            AppTitleBar.Measure(new Size(widthDip, 200));
            titleH = AppTitleBar.DesiredSize.Height;
            if (titleH < 1) titleH = 40;
        }

        // MainPage analytical/clamped measure — never trust Page.DesiredSize (TextBox inflate).
        double pageH;
        if (RootFrame.Content is MainPage page)
            pageH = page.MeasureTightContentHeight(widthDip);
        else if (RootFrame.Content is FrameworkElement pageEl)
        {
            pageEl.InvalidateMeasure();
            pageEl.Measure(new Size(widthDip, double.PositiveInfinity));
            pageH = pageEl.DesiredSize.Height;
        }
        else
        {
            root.InvalidateMeasure();
            root.Measure(new Size(widthDip, double.PositiveInfinity));
            pageH = Math.Max(0, root.DesiredSize.Height - titleH);
        }

        // Prefer laid-out page height once arrange has happened.
        if (RootFrame.Content is MainPage mainPage)
        {
            try { root.UpdateLayout(); } catch { /* ignore */ }
            var laidOut = mainPage.LaidOutContentHeight;
            if (laidOut > 40)
                pageH = Math.Min(pageH, laidOut);
        }

        var heightDip = titleH + pageH;
        if (heightDip <= 0) return;

        var w = Math.Max(480, widthPx);
        var desiredClientPx = Math.Max(140, (int)Math.Ceiling(heightDip * scale));
        // WinUI bug: with ExtendsContentIntoTitleBar, ResizeClient adds TitleBar.Height again.
        // Request (desired - titleBarPx) so the resulting ClientSize matches desiredClientPx.
        // https://github.com/microsoft/microsoft-ui-xaml/issues/9529
        var titleBarPx = AppWindow.TitleBar.Height;
        if (titleBarPx < 1)
            titleBarPx = (int)Math.Ceiling(titleH * scale);
        var requestPx = Math.Max(100, desiredClientPx - titleBarPx);
        try
        {
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(w, requestPx));
        }
        catch
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(w, desiredClientPx));
        }
    }

    public void AllowClose() => _allowClose = true;

    public bool IsSettingsOpen => RootFrame.Content is SettingsPage;

    public void SetChromeTitle(string title, bool showBack = false)
    {
        Title = title;
        AppTitleBar.Title = title;
        AppTitleBar.IsBackButtonVisible = showBack;
    }

    public void CancelSettingsTransientUi()
    {
        if (RootFrame.Content is SettingsPage settings)
            settings.CancelTransientUi();
    }

    public void NavigateHome()
    {
        CancelSettingsTransientUi();
        if (RootFrame.Content is MainPage)
        {
            SetChromeTitle("Glance");
            return;
        }
        RootFrame.Navigate(typeof(MainPage));
        SetChromeTitle("Glance");
        SnapToContent(forceCompactWidth: true);
        DispatcherQueue.TryEnqueue(() => SnapToContent(forceCompactWidth: true));
    }

    public void NavigateSettings()
    {
        if (RootFrame.Content is SettingsPage) return;
        RootFrame.Navigate(typeof(SettingsPage));
        SetChromeTitle("设置", showBack: true);
        SnapToContent(forceCompactWidth: true);
        DispatcherQueue.TryEnqueue(() => SnapToContent(forceCompactWidth: true));
    }
}
