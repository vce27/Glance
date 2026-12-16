namespace Glance.Core;

/// <summary>Startup argv helpers (--minimized / --show).</summary>
public static class LaunchArgs
{
    public const string Minimized = "--minimized";
    public const string Show = "--show";

    public static bool ShouldStartMinimized(IEnumerable<string> args, bool startInTray = false)
    {
        var forceShow = false;
        var forceTray = false;
        foreach (var a in args)
        {
            if (string.Equals(a, Show, StringComparison.OrdinalIgnoreCase))
                forceShow = true;
            else if (string.Equals(a, Minimized, StringComparison.OrdinalIgnoreCase))
                forceTray = true;
        }
        if (forceShow) return false;
        return forceTray || startInTray;
    }
}
