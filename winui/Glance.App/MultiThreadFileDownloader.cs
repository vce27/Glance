using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Glance.Core;
using Velopack.Sources;

namespace Glance.App;

/// <summary>
/// Velopack downloader: concurrent mirror race (CN) + Range multi-part + resumable single-stream.
/// </summary>
internal sealed class MultiThreadFileDownloader : HttpClientFileDownloader
{
    private const long MinBytesForParallel = 2 * 1024 * 1024; // 2 MB
    private const int ProbeTimeoutSeconds = 4;
    /// <summary>Velopack timeouts are minutes; keep metadata (API / releases.win.json) snappy.</summary>
    private const double MetaTimeoutMinutes = 0.2; // 12 seconds
    private readonly int _parts;

    public MultiThreadFileDownloader(int parts = 8)
    {
        _parts = Math.Clamp(parts, 2, 16);
    }

    public override async Task DownloadFile(
        string url,
        string targetFile,
        Action<int> progress,
        IDictionary<string, string>? headers = null,
        double timeout = 30,
        CancellationToken cancelToken = default)
    {
        var urls = await RaceRankUrlsAsync(url, headers, timeout, cancelToken).ConfigureAwait(false);
        var partial = targetFile + ".partial";
        Exception? last = null;

        foreach (var candidate in urls)
        {
            try
            {
                // Fresh download: try parallel Range first. Partial already present → resume only.
                var hasPartial = File.Exists(partial) && new FileInfo(partial).Length > 0;
                var parallel = false;
                if (!hasPartial)
                {
                    try
                    {
                        parallel = await TryDownloadParallelAsync(candidate, targetFile, progress, headers, timeout, cancelToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancelToken.IsCancellationRequested)
                    {
                        Debug.WriteLine("Parallel download unavailable, trying single stream: " + ex.Message);
                    }
                }
                if (parallel)
                {
                    TryDelete(partial);
                    return;
                }

                if (await TryDownloadResumableAsync(
                        candidate, targetFile, partial, progress, headers, timeout, cancelToken)
                    .ConfigureAwait(false))
                    return;
            }
            catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                Debug.WriteLine("download candidate failed: " + candidate + " → " + ex.Message);
                // Keep .partial for resume on the next mirror / retry.
            }
        }

        if (last is not null) throw last;
        await base.DownloadFile(url, targetFile, progress, headers, timeout, cancelToken)
            .ConfigureAwait(false);
        TryDelete(partial);
    }

    public override Task<byte[]> DownloadBytes(
        string url, IDictionary<string, string>? headers, double timeout)
        => RaceMetaAsync(
            url,
            timeout,
            async (candidate, attemptTimeout, ct) =>
            {
                using var client = CreateHttpClient(headers, attemptTimeout);
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                using var resp = await client.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            });

    public override Task<string> DownloadString(
        string url, IDictionary<string, string>? headers, double timeout)
        => RaceMetaAsync(
            url,
            timeout,
            async (candidate, attemptTimeout, ct) =>
            {
                using var client = CreateHttpClient(headers, attemptTimeout);
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                using var resp = await client.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            });

    /// <summary>
    /// Concurrent mirror race for tiny payloads (release feed / API JSON).
    /// Avoids sequential 30-minute Velopack timeouts that freeze "检查更新".
    /// </summary>
    private async Task<T> RaceMetaAsync<T>(
        string url,
        double timeout,
        Func<string, double, CancellationToken, Task<T>> download)
    {
        var candidates = GitHubDownloadUrls.Candidates(url);
        var attemptTimeout = Math.Min(timeout <= 0 ? MetaTimeoutMinutes : timeout, MetaTimeoutMinutes);
        if (candidates.Count == 1)
            return await download(candidates[0], attemptTimeout, CancellationToken.None).ConfigureAwait(false);

        using var cts = new CancellationTokenSource();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = candidates.Count;
        Exception? last = null;

        foreach (var candidate in candidates)
        {
            var mirror = candidate;
            _ = Task.Run(async () =>
            {
                try
                {
                    var value = await download(mirror, attemptTimeout, cts.Token).ConfigureAwait(false);
                    if (tcs.TrySetResult(value))
                        cts.Cancel();
                }
                catch (Exception ex)
                {
                    if (ex is not OperationCanceledException)
                    {
                        last = ex;
                        Debug.WriteLine("meta mirror miss: " + mirror + " → " + ex.Message);
                    }

                    if (Interlocked.Decrement(ref remaining) == 0)
                        tcs.TrySetException(last ?? ex);
                }
            });
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Probe all mirrors concurrently; fastest success first (BrimDeck DownloadRoutes-style).</summary>
    private async Task<IReadOnlyList<string>> RaceRankUrlsAsync(
        string url,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken)
    {
        var candidates = GitHubDownloadUrls.Candidates(url);
        if (candidates.Count <= 1) return candidates;

        using var probes = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
        var tasks = candidates.Select(async candidate =>
        {
            var ok = await ProbeReachableAsync(candidate, headers, timeout, probes.Token).ConfigureAwait(false);
            return (Url: candidate, Ok: ok);
        }).ToList();
        string? first = null;
        while (tasks.Count > 0)
        {
            var completed = await Task.WhenAny(tasks).ConfigureAwait(false);
            tasks.Remove(completed);
            var result = await completed.ConfigureAwait(false);
            if (result.Ok) { first = result.Url; break; }
        }
        probes.Cancel();
        cancelToken.ThrowIfCancellationRequested();
        if (first is null) return candidates;
        var ranked = new List<string> { first };

        // Append unreachable so we still try them if the "fast" ones fail mid-transfer.
        foreach (var c in candidates)
        {
            if (!ranked.Contains(c, StringComparer.OrdinalIgnoreCase))
                ranked.Add(c);
        }

        return ranked;
    }

    private async Task<bool> ProbeReachableAsync(
        string url,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
            linked.CancelAfter(TimeSpan.FromSeconds(ProbeTimeoutSeconds));
            using var client = CreateHttpClient(headers, HeaderTimeout(timeout));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await client.SendAsync(
                req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode
                   || resp.StatusCode == HttpStatusCode.PartialContent;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Single-stream with HTTP Range append into .partial (断点续传).</summary>
    private async Task<bool> TryDownloadResumableAsync(
        string url,
        string targetFile,
        string partialFile,
        Action<int> progress,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken,
        int restarts = 0)
    {
        using var client = CreateHttpClient(headers, HeaderTimeout(timeout));
        var meta = await ProbeLengthAsync(client, url, cancelToken).ConfigureAwait(false);
        if (meta is null) return false;

        var (total, acceptsRanges) = meta.Value;
        if (total <= 0) return false;

        var dir = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        long existing = 0;
        if (File.Exists(partialFile))
        {
            existing = new FileInfo(partialFile).Length;
            if (existing > total)
            {
                TryDelete(partialFile);
                existing = 0;
            }
            else if (existing == total)
            {
                File.Move(partialFile, targetFile, overwrite: true);
                progress(100);
                return true;
            }
            else if (existing > 0 && !acceptsRanges)
            {
                // Cannot resume without Range — restart.
                TryDelete(partialFile);
                existing = 0;
            }
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            req.Headers.Range = new RangeHeaderValue(existing, null);

        using var resp = await client.SendAsync(
            req, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);

        if (existing > 0)
        {
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                // Server ignored Range (or sent an unverifiable full body) — restart clean.
                resp.Dispose();
                return await RestartResumableAsync(
                    url, targetFile, partialFile, progress, headers, timeout, cancelToken, restarts)
                    .ConfigureAwait(false);
            }

            if (resp.StatusCode != HttpStatusCode.PartialContent)
                throw new InvalidOperationException($"resume HTTP {(int)resp.StatusCode}");

            // Never stitch bytes from a different offset or representation: the .partial may be
            // left over from another mirror or an older build of the same URL.
            var range = resp.Content.Headers.ContentRange;
            if (range is not { From: long from, To: long to } || from != existing || to != total - 1)
            {
                Debug.WriteLine(
                    $"resume mismatch: partial={existing}/{total} range={range?.From}-{range?.To} — restarting");
                resp.Dispose();
                return await RestartResumableAsync(
                    url, targetFile, partialFile, progress, headers, timeout, cancelToken, restarts)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            if (resp.StatusCode == HttpStatusCode.PartialContent
                && resp.Content.Headers.ContentRange is { From: long start } && start != 0)
                throw new InvalidOperationException("unexpected range start for full download");
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"download HTTP {(int)resp.StatusCode}");
        }

        await using var src = await resp.Content.ReadAsStreamAsync(cancelToken).ConfigureAwait(false);
        await using (var dst = new FileStream(
                         partialFile,
                         existing > 0 ? FileMode.Append : FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         80 * 1024,
                         true))
        {
            var buffer = new byte[80 * 1024];
            var done = existing;
            var lastPct = -1;
            int read;
            while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), cancelToken)
                       .ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), cancelToken).ConfigureAwait(false);
                done += read;
                var pct = (int)(done * 100 / total);
                if (pct - lastPct >= 1 || pct >= 100)
                {
                    lastPct = pct;
                    progress(Math.Clamp(pct, 0, 100));
                }
            }
        }

        var finalLen = new FileInfo(partialFile).Length;
        if (finalLen != total)
            throw new InvalidOperationException($"short download: {finalLen}/{total}");

        File.Move(partialFile, targetFile, overwrite: true);
        progress(100);
        return true;
    }

    /// <summary>Drop a mismatched .partial once; if the retry also mismatches, fail this mirror.</summary>
    private async Task<bool> RestartResumableAsync(
        string url,
        string targetFile,
        string partialFile,
        Action<int> progress,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken,
        int restarts)
    {
        TryDelete(partialFile);
        if (restarts >= 1) return false;
        return await TryDownloadResumableAsync(
            url, targetFile, partialFile, progress, headers, timeout, cancelToken, restarts + 1)
            .ConfigureAwait(false);
    }

    private static async Task<(long Length, bool AcceptsRanges)?> ProbeLengthAsync(
        HttpClient client, string url, CancellationToken cancelToken)
    {
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var probe = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancelToken)
                   .ConfigureAwait(false))
        {
            if (probe.IsSuccessStatusCode && probe.Content.Headers.ContentLength is long len && len > 0)
                return (len, SupportsRanges(probe));
        }

        using var get = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancelToken)
            .ConfigureAwait(false);
        if (!get.IsSuccessStatusCode) return null;
        if (get.Content.Headers.ContentLength is not long bodyLen || bodyLen <= 0)
            return null;
        return (bodyLen, SupportsRanges(get));
    }

    private async Task<bool> TryDownloadParallelAsync(
        string url,
        string targetFile,
        Action<int> progress,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken)
    {
        using var client = CreateHttpClient(headers, HeaderTimeout(timeout));
        var meta = await ProbeLengthAsync(client, url, cancelToken).ConfigureAwait(false);
        if (meta is null) return false;

        var (total, acceptsRanges) = meta.Value;
        if (!acceptsRanges || total < MinBytesForParallel)
            return false;

        var partSize = (total + _parts - 1) / _parts;
        var tempDir = Path.Combine(Path.GetTempPath(), "GlanceDl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var partFiles = new string[_parts];
            var done = 0L;
            var lastPct = -1;
            var gate = new object();

            void Report()
            {
                var pct = total <= 0 ? 0 : (int)(Interlocked.Read(ref done) * 100 / total);
                if (pct - lastPct < 2 && pct < 100) return;
                lastPct = pct;
                progress(Math.Clamp(pct, 0, 100));
            }

            var tasks = new Task[_parts];
            for (var i = 0; i < _parts; i++)
            {
                var index = i;
                var start = index * partSize;
                var end = Math.Min(total - 1, start + partSize - 1);
                partFiles[index] = Path.Combine(tempDir, $"part-{index:D2}.bin");

                tasks[index] = Task.Run(async () =>
                {
                    using var partClient = CreateHttpClient(headers, HeaderTimeout(timeout));
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(start, end);
                    using var resp = await partClient.SendAsync(
                        req, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);
                    if (resp.StatusCode != HttpStatusCode.PartialContent)
                        throw new InvalidOperationException($"Range download HTTP {(int)resp.StatusCode}");
                    if (resp.Content.Headers.ContentRange is not { From: var from, To: var to }
                        || from != start || to != end)
                        throw new InvalidOperationException("server ignored Range (full body)");

                    await using var src = await resp.Content.ReadAsStreamAsync(cancelToken).ConfigureAwait(false);
                    await using var dst = new FileStream(
                        partFiles[index], FileMode.Create, FileAccess.Write, FileShare.None, 80 * 1024, true);
                    var buffer = new byte[80 * 1024];
                    long got = 0;
                    int read;
                    while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), cancelToken)
                               .ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), cancelToken).ConfigureAwait(false);
                        got += read;
                        Interlocked.Add(ref done, read);
                        lock (gate) Report();
                    }

                    var expect = end - start + 1;
                    if (got < expect)
                        throw new InvalidOperationException($"short Range part {index}: {got}/{expect}");
                }, cancelToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            var dir = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            await using (var output = new FileStream(
                             targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 80 * 1024, true))
            {
                for (var i = 0; i < _parts; i++)
                {
                    await using var part = new FileStream(
                        partFiles[i], FileMode.Open, FileAccess.Read, FileShare.Read, 80 * 1024, true);
                    await part.CopyToAsync(output, cancelToken).ConfigureAwait(false);
                }
            }

            if (lastPct < 100) progress(100);
            return true;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static bool SupportsRanges(HttpResponseMessage response)
    {
        if (response.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase))
            return true;
        if (response.StatusCode == HttpStatusCode.PartialContent)
            return true;
        // GitHub CDN often omits Accept-Ranges on HEAD; still attempt Range and fall back on failure.
        return response.Content.Headers.ContentLength is > MinBytesForParallel;
    }

    // ResponseHeadersRead keeps the stream outside this timeout.
    private static double HeaderTimeout(double minutes)
        => Math.Min(minutes <= 0 ? 0.25 : minutes, 0.25);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
