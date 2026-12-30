using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Glance.App;

/// <summary>
/// Mica with a pinned neutral tint instead of the desktop wallpaper tint. Plain
/// <see cref="MicaBackdrop"/> samples the wallpaper colour, so green/blue wallpapers make the
/// whole window look green; this keeps the Mica texture/transparency but forces a neutral
/// light/dark tint so the window surface stays neutral.
/// </summary>
public sealed class NeutralMicaBackdrop : SystemBackdrop
{
    // Keep a hint of Mica texture while making the wallpaper colour contribution negligible.
    private const float TintOpacity = 0.90f;
    private const float LuminosityOpacity = 0.90f;

    private readonly MicaController _controller = new() { Kind = MicaKind.Base };
    private SystemBackdropConfiguration? _configuration;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        ApplyNeutralTint(_configuration.Theme);
        _controller.AddSystemBackdropTarget(connectedTarget);
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        _controller.RemoveSystemBackdropTarget(disconnectedTarget);
        base.OnTargetDisconnected(disconnectedTarget);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
        if (_configuration is not null)
            ApplyNeutralTint(_configuration.Theme);
    }

    private void ApplyNeutralTint(SystemBackdropTheme theme)
    {
        var dark = theme == SystemBackdropTheme.Dark;
        var neutral = dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243);
        _controller.TintColor = neutral;
        _controller.TintOpacity = TintOpacity;
        _controller.LuminosityOpacity = LuminosityOpacity;
        _controller.FallbackColor = dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243);
    }
}
