using System.Diagnostics;
using System.Reflection;

namespace Glance.Setup;

internal static class InstallerService
{
    public const string PayloadResourceName = "Glance.Setup.VelopackSetup.exe";

    public static string DefaultInstallDir
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Glance");

    public static string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static bool HasPayload()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        return s is { Length: > 0 };
    }

    public static string PayloadSizeLabel()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        if (s is null || s.Length <= 0) return "";
        var mb = s.Length / (1024.0 * 1024.0);
        return $"约 {mb:0.#} MB · 仅为当前用户安装，无需管理员权限";
    }

    public static async Task RunAsync(string installDir, bool desktopShortcut, IProgress<string>? status, CancellationToken ct)
    {
        Directory.CreateDirectory(installDir);
        status?.Report("正在解压安装程序…");

        var bootstrap = await ExtractPayloadAsync(ct).ConfigureAwait(false);
        try
        {
            status?.Report("正在安装 Glance…");
            var psi = new ProcessStartInfo
            {
                FileName = bootstrap,
                Arguments = $"--silent --installto \"{installDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 Velopack 安装程序。");
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"安装失败（退出码 {proc.ExitCode}）。");

            var exe = Path.Combine(installDir, "current", "Glance.exe");
            if (!File.Exists(exe))
                exe = Path.Combine(installDir, "Glance.exe");
            if (!File.Exists(exe))
                throw new InvalidOperationException("安装完成但未找到 Glance.exe。");

            status?.Report("正在创建快捷方式…");
            ShellLink.TryCreateStartMenuShortcut(exe);
            if (desktopShortcut)
                ShellLink.TryCreateDesktopShortcut(exe);
        }
        finally
        {
            try { File.Delete(bootstrap); } catch { /* ignore */ }
        }
    }

    public static void LaunchApp(string installDir)
    {
        var exe = Path.Combine(installDir, "current", "Glance.exe");
        if (!File.Exists(exe))
            exe = Path.Combine(installDir, "Glance.exe");
        if (!File.Exists(exe)) return;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    private static async Task<string> ExtractPayloadAsync(CancellationToken ct)
    {
        await using var src = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        if (src is null)
            throw new InvalidOperationException("安装包缺少 Velopack 载荷。请使用 CI 发布的 Glance-win-Setup.exe。");

        var path = Path.Combine(Path.GetTempPath(), $"Glance-Velopack-{Guid.NewGuid():N}.exe");
        await using var dst = File.Create(path);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        return path;
    }
}
