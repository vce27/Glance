using System.Diagnostics;
using System.Reflection;
using Glance.Core;
using Velopack;
using Velopack.Sources;

namespace Glance.App;

public sealed class AppUpdateService
{
    /// <summary>GitHub repo that hosts Velopack release assets.</summary>
    public const string GitHubRepoUrl = "https://github.com/vce27/Glance";
    /// <summary>Static latest/download base — skips api.github.com (often slow/blocked in CN).</summary>
    public const string LatestDownloadBaseUrl = GitHubRepoUrl + "/releases/latest/download/";
    public const string LatestSetupUrl = LatestDownloadBaseUrl + "Glance-win-Setup.exe";
    public const string LatestReleasePageUrl = GitHubRepoUrl + "/releases/latest";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Velopack source timeout is in minutes; keep release-feed probes short (12 s).</summary>
    private const double SourceTimeoutMinutes = 0.2;

    private readonly UpdateManager _mgr;
    private readonly object _gate = new();
    private UpdateInfo? _pending;
    private int _downloadSeq;
    private bool _downloadReady;
    private bool _downloading;
    private int _downloadProgress;
    private string? _downloadError;
    /// <summary>Completed when the in-flight download (guarded by <see cref="_downloading"/>) finishes.</summary>
    private TaskCompletionSource? _downloadDone;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private CancellationTokenSource? _automatic;
    private VelopackAsset? _prepared;

    public AppUpdateService(string? localSourceOverride = null)
    {
        // Large nupkg (~100MB): parallel Range download; falls back to single-stream.
        IFileDownloader downloader = new MultiThreadFileDownloader(parts: 8);
        IUpdateSource source = !string.IsNullOrWhiteSpace(localSourceOverride)
            ? new SimpleFileSource(new DirectoryInfo(localSourceOverride))
            // SimpleWebSource hits releases.win.json under latest/download (mirrored).
            // GithubSource would first call api.github.com and hang for minutes in CN.
            : new SimpleWebSource(LatestDownloadBaseUrl, downloader, timeout: SourceTimeoutMinutes);
        _mgr = new UpdateManager(source);
        if (_mgr.IsInstalled && _mgr.UpdatePendingRestart is { } prepared)
        {
            _prepared = prepared;
            _downloadReady = true;
            _downloadProgress = 100;
            LastCheck = new(UpdateCheckKind.UpdateAvailable, CurrentVersionDisplay,
                prepared.Version.ToString(), "更新已就绪");
        }
    }

    public bool IsInstalled => _mgr.IsInstalled;

    public UpdateCheckOutcome? LastCheck { get; private set; }

    public bool IsDownloading
    {
        get { lock (_gate) return _downloading; }
    }

    public bool IsDownloadReady
    {
        get { lock (_gate) return _downloadReady; }
    }

    public int DownloadProgress
    {
        get { lock (_gate) return _downloadProgress; }
    }

    public string? DownloadError
    {
        get { lock (_gate) return _downloadError; }
    }

    /// <summary>Raised on any download state change (progress / ready / failed).</summary>
    public event Action? StateChanged;

    public string CurrentVersionDisplay
    {
        get
        {
            if (_mgr.CurrentVersion is not null)
                return _mgr.CurrentVersion.ToString();
            return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "dev";
        }
    }

    public async Task<UpdateCheckOutcome> CheckAsync(CancellationToken ct = default)
    {
        await _checkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsDownloading && LastCheck is { } downloading) return downloading;
            var previous = LastCheck;
            var result = await CheckCoreAsync(ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (_downloadReady && _prepared is not null && result.Kind != UpdateCheckKind.UpdateAvailable
                    && previous?.Kind == UpdateCheckKind.UpdateAvailable)
                    result = LastCheck = previous;
            }
            RaiseStateChanged();
            return result;
        }
        finally { _checkGate.Release(); }
    }

    private async Task<UpdateCheckOutcome> CheckCoreAsync(CancellationToken ct)
    {
        if (!_mgr.IsInstalled)
        {
            return LastCheck = new UpdateCheckOutcome(
                UpdateCheckKind.NotInstalled,
                CurrentVersionDisplay,
                null,
                "当前为构建版（本地编译，非安装版），不支持自动更新；需通过安装包运行才可使用");
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(CheckTimeout);
            var checkTask = _mgr.CheckForUpdatesAsync();
            var completed = await Task.WhenAny(checkTask, Task.Delay(Timeout.Infinite, linked.Token))
                .ConfigureAwait(false);
            if (completed != checkTask)
            {
                // The abandoned check keeps running in the background — observe its fault
                // so a late failure never surfaces as an unobserved task exception.
                _ = checkTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                ct.ThrowIfCancellationRequested();
                return LastCheck = new UpdateCheckOutcome(
                    UpdateCheckKind.Failed,
                    CurrentVersionDisplay,
                    null,
                    "检查更新超时，可点「手动下载安装包」或稍后重试");
            }

            var info = await checkTask.ConfigureAwait(false);
            lock (_gate)
            {
                _pending = info;
                // New remote version invalidates a previous preload.
                if (info is not null && _downloadReady && _prepared is { } prepared
                    && prepared.Version.ToString() != info.TargetFullRelease.Version.ToString())
                {
                    _downloadReady = false;
                    _prepared = null;
                    _downloadProgress = 0;
                    _downloadError = null;
                }
            }

            if (info is null)
            {
                return LastCheck = new UpdateCheckOutcome(
                    UpdateCheckKind.UpToDate,
                    CurrentVersionDisplay,
                    null,
                    "当前已是最新版本");
            }

            var remote = info.TargetFullRelease.Version.ToString();
            var notes = SanitizeReleaseNotes(info.TargetFullRelease.NotesMarkdown);
            var message = string.IsNullOrWhiteSpace(notes)
                ? $"发现新版本 {remote}"
                : $"发现新版本 {remote}\n\n更新说明：\n{notes}";
            return LastCheck = new UpdateCheckOutcome(
                UpdateCheckKind.UpdateAvailable,
                CurrentVersionDisplay,
                remote,
                message,
                notes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("update check failed: " + ex);
            return LastCheck = new UpdateCheckOutcome(
                UpdateCheckKind.Failed,
                CurrentVersionDisplay,
                null,
                "检查更新失败：" + FriendlyUpdateError(ex, isCheck: true));
        }
    }

    public void SetAutomaticUpdates(bool enabled)
    {
        lock (_gate)
        {
            if (!enabled)
            {
                _automatic?.Cancel();
                _automatic?.Dispose();
                _automatic = null;
                return;
            }
            if (_automatic is not null || !IsInstalled) return;
            _automatic = new CancellationTokenSource();
            var token = _automatic.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                    while (!token.IsCancellationRequested)
                    {
                        var delay = TimeSpan.FromHours(6);
                        if (!IsDownloadReady)
                        {
                            var check = await CheckAsync(token).ConfigureAwait(false);
                            if (check.Kind == UpdateCheckKind.UpdateAvailable && !token.IsCancellationRequested)
                            {
                                StartBackgroundDownload(token);
                                while (IsDownloading)
                                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                            }
                            if (!IsDownloadReady && check.Kind != UpdateCheckKind.UpToDate
                                && check.Kind != UpdateCheckKind.NotInstalled)
                                delay = TimeSpan.FromMinutes(5);
                        }
                        await Task.Delay(delay, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) { Debug.WriteLine("Automatic update check: " + ex); }
            });
        }
    }

    public void StartBackgroundDownload(CancellationToken ct = default)
    {
        UpdateInfo? info;
        int seq;
        TaskCompletionSource done;
        lock (_gate)
        {
            info = _pending;
            if (info is null || _downloadReady || _downloading) return;
            _downloading = true;
            _downloadProgress = 0;
            _downloadError = null;
            seq = ++_downloadSeq;
            done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _downloadDone = done;
        }
        RaiseStateChanged();

        _ = Task.Run(async () =>
        {
            try
            {
                await _mgr.DownloadUpdatesAsync(
                    info,
                    p =>
                    {
                        lock (_gate)
                        {
                            if (seq != _downloadSeq) return;
                            _downloadProgress = p;
                        }
                        RaiseStateChanged();
                    }, ct).ConfigureAwait(false);

                lock (_gate)
                {
                    if (seq != _downloadSeq) return;
                    _downloadReady = true;
                    _prepared = info.TargetFullRelease;
                    _downloading = false;
                    _downloadProgress = 100;
                    _downloadError = null;
                }
                RaiseStateChanged();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("update preload failed: " + ex);
                lock (_gate)
                {
                    if (seq != _downloadSeq) return;
                    _downloading = false;
                    _downloadReady = false;
                    _downloadError = ct.IsCancellationRequested ? null : FriendlyUpdateError(ex, isCheck: false);
                }
                RaiseStateChanged();
            }
            finally
            {
                done.TrySetResult();
            }
        });
    }

    /// <summary>Wait until no download is in flight (background preload or another caller's).</summary>
    private async Task WaitForDownloadAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? wait;
            lock (_gate)
            {
                if (!_downloading) return;
                wait = _downloadDone?.Task;
            }
            if (wait is null) return;
            try
            {
                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("update download wait: " + ex);
                return;
            }
        }
    }

    /// <summary>Install already-downloaded update (or download then install).</summary>
    public async Task<UpdateApplyOutcome> ApplyAsync(
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        if (!_mgr.IsInstalled)
            return new UpdateApplyOutcome(false, "当前构建不支持自动更新");

        var ownsDownload = false;
        var seq = 0;
        try
        {
            // A background preload may already be running — wait for it rather than racing a second download.
            await WaitForDownloadAsync(ct).ConfigureAwait(false);

            VelopackAsset? prepared;
            lock (_gate) prepared = _prepared;
            if (prepared is not null)
            {
                _mgr.ApplyUpdatesAndRestart(prepared);
                return new UpdateApplyOutcome(true, "正在安装更新并重启…");
            }

            UpdateInfo? info;
            lock (_gate) info = _pending;
            if (info is null)
            {
                info = await _mgr.CheckForUpdatesAsync().ConfigureAwait(false);
                if (info is null)
                    return new UpdateApplyOutcome(false, "当前已是最新版本");
                lock (_gate) _pending = info;
            }

            TaskCompletionSource? done = null;
            lock (_gate)
            {
                if (_downloading)
                {
                    // Someone raced us into a download; wait for that one below.
                    seq = -1;
                }
                else
                {
                    _downloading = true;
                    _downloadError = null;
                    _downloadProgress = 0;
                    seq = ++_downloadSeq;
                    ownsDownload = true;
                    done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _downloadDone = done;
                }
            }

            if (!ownsDownload)
            {
                await WaitForDownloadAsync(ct).ConfigureAwait(false);
                lock (_gate) prepared = _prepared;
                if (prepared is null)
                    return new UpdateApplyOutcome(false, "更新正在下载，请稍候重试");
                _mgr.ApplyUpdatesAndRestart(prepared);
                return new UpdateApplyOutcome(true, "正在安装更新并重启…");
            }

            RaiseStateChanged();
            var target = info.TargetFullRelease;
            await _mgr.DownloadUpdatesAsync(
                info,
                p =>
                {
                    progress?.Report(p);
                    lock (_gate)
                    {
                        if (seq == _downloadSeq) _downloadProgress = p;
                    }
                    RaiseStateChanged();
                },
                ct).ConfigureAwait(false);

            lock (_gate)
            {
                if (seq == _downloadSeq)
                {
                    _downloadReady = true;
                    _prepared = target;
                    _downloading = false;
                    _downloadProgress = 100;
                    _downloadError = null;
                }
                done?.TrySetResult();
            }
            RaiseStateChanged();

            _mgr.ApplyUpdatesAndRestart(target);
            return new UpdateApplyOutcome(true, "正在安装更新并重启…");
        }
        catch (Exception ex)
        {
            Debug.WriteLine("update apply failed: " + ex);
            lock (_gate)
            {
                // Only clear download state if this call owned the in-flight download;
                // never clobber a background preload we merely waited on.
                if (ownsDownload && seq == _downloadSeq)
                {
                    _downloading = false;
                    _downloadDone?.TrySetResult();
                }
                if (ownsDownload) _downloadError = ex.Message;
            }
            RaiseStateChanged();
            return new UpdateApplyOutcome(false, "更新失败：" + FriendlyUpdateError(ex, isCheck: false));
        }
    }

    /// <summary>Map raw network/HTTP exceptions to short Chinese guidance for the UI.</summary>
    private static string FriendlyUpdateError(Exception ex, bool isCheck)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is System.Net.Http.HttpRequestException hre)
            {
                return hre.StatusCode is { } sc
                    ? $"更新服务器返回异常（HTTP {(int)sc}），请稍后重试"
                    : "无法连接更新服务器，请检查网络或代理";
            }
            if (e is TaskCanceledException or TimeoutException or OperationCanceledException)
                return "连接更新服务器超时，请检查网络或代理";
            if (e is System.Net.Sockets.SocketException)
                return "无法连接更新服务器，请检查网络或代理";
        }
        return isCheck ? "无法连接更新服务器，请检查网络或代理" : "更新安装包下载或安装失败，请稍后重试";
    }

    public void ApplyOnExitIfReady()
    {
        VelopackAsset? prepared;
        lock (_gate) prepared = _downloadReady ? _prepared : null;
        if (prepared is null || !_mgr.IsInstalled) return;
        try { _mgr.WaitExitThenApplyUpdates(prepared, silent: true, restart: false); }
        catch (Exception ex) { Debug.WriteLine("Update on exit: " + ex); }
    }

    /// <summary>Version of a downloaded update that will be applied on next launch, if any.</summary>
    public string? PreparedStartupVersion
    {
        get
        {
            VelopackAsset? prepared;
            lock (_gate) prepared = _downloadReady ? _prepared : null;
            return prepared is not null && _mgr.IsInstalled ? prepared.Version.ToString() : null;
        }
    }

    public bool ApplyOnStartupIfReady()
    {
        VelopackAsset? prepared;
        lock (_gate) prepared = _downloadReady ? _prepared : null;
        if (prepared is null || !_mgr.IsInstalled) return false;
        try
        {
            _mgr.ApplyUpdatesAndRestart(prepared);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Update on startup: " + ex);
            return false;
        }
    }

    public static void OpenManualSetupDownload()
    {
        // Prefer CN mirror for the ~100MB Setup; fall back to GitHub / release page.
        foreach (var url in GitHubDownloadUrls.Candidates(LatestSetupUrl).Append(LatestReleasePageUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                return;
            }
            catch { /* try next */ }
        }
    }

    private void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(); }
        catch { /* ignore */ }
    }

    private static string? SanitizeReleaseNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return null;
        var lines = markdown
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l
                .TrimStart('#', ' ', '-', '*')
                .Replace("**", "")
                .Trim())
            .Where(l => l.Length > 0
                        && !l.StartsWith("下载", StringComparison.Ordinal)
                        && !l.StartsWith("Glance-win-", StringComparison.OrdinalIgnoreCase)
                        && !l.StartsWith("`*.nupkg", StringComparison.Ordinal))
            .Take(12)
            .Select(l => "· " + l)
            .ToArray();
        return lines.Length == 0 ? null : string.Join("\n", lines);
    }
}

public enum UpdateCheckKind
{
    NotInstalled,
    UpToDate,
    UpdateAvailable,
    Failed,
}

public sealed record UpdateCheckOutcome(
    UpdateCheckKind Kind,
    string CurrentVersion,
    string? RemoteVersion,
    string Message,
    string? Notes = null);

public sealed record UpdateApplyOutcome(bool Started, string Message);
