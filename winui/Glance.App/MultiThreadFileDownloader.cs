using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Glance.Core;
using Velopack.Sources;

namespace Glance.App;

/// <summary>
/// Velopack downloader: GitHub mirror probe (CN) + HTTP Range multi-part transfer.
/// Falls back to next mirror / direct / single-stream when needed.
/// </summary>
internal sealed class MultiThreadFileDownloader : HttpClientFileDownloader
{
    private const long MinBytesForParallel = 2 * 1024 * 1024; // 2 MB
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
        var urls = await PickDownloadUrlsAsync(url, headers, timeout, cancelToken).ConfigureAwait(false);
        Exception? last = null;

        foreach (var candidate in urls)
        {
            try
            {
                if (await TryDownloadParallelAsync(candidate, targetFile, progress, headers, timeout, cancelToken)
                        .ConfigureAwait(false))
                    return;

                await base.DownloadFile(candidate, targetFile, progress, headers, timeout, cancelToken)
                    .ConfigureAwait(false);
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
                try { if (File.Exists(targetFile)) File.Delete(targetFile); } catch { /* ignore */ }
            }
        }

        if (last is not null) throw last;
        await base.DownloadFile(url, targetFile, progress, headers, timeout, cancelToken)
            .ConfigureAwait(false);
    }

    public override async Task<byte[]> DownloadBytes(
        string url, IDictionary<string, string>? headers, double timeout)
    {
        foreach (var candidate in GitHubDownloadUrls.Candidates(url))
        {
            try
            {
                return await base.DownloadBytes(candidate, headers, timeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DownloadBytes mirror miss: " + candidate + " → " + ex.Message);
            }
        }

        return await base.DownloadBytes(url, headers, timeout).ConfigureAwait(false);
    }

    public override async Task<string> DownloadString(
        string url, IDictionary<string, string>? headers, double timeout)
    {
        foreach (var candidate in GitHubDownloadUrls.Candidates(url))
        {
            try
            {
                return await base.DownloadString(candidate, headers, timeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DownloadString mirror miss: " + candidate + " → " + ex.Message);
            }
        }

        return await base.DownloadString(url, headers, timeout).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> PickDownloadUrlsAsync(
        string url,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken)
    {
        var candidates = GitHubDownloadUrls.Candidates(url);
        if (candidates.Count <= 1) return candidates;

        // Quick probe: prefer first mirror that answers Range within a few seconds.
        var ranked = new List<string>();
        foreach (var candidate in candidates)
        {
            cancelToken.ThrowIfCancellationRequested();
            if (await ProbeReachableAsync(candidate, headers, timeout, cancelToken).ConfigureAwait(false))
                ranked.Add(candidate);
        }

        // If every probe failed (flaky network), still try the full candidate list.
        return ranked.Count > 0 ? ranked : candidates;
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
            linked.CancelAfter(TimeSpan.FromSeconds(8));
            using var client = CreateHttpClient(headers, timeout);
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

    private async Task<bool> TryDownloadParallelAsync(
        string url,
        string targetFile,
        Action<int> progress,
        IDictionary<string, string>? headers,
        double timeout,
        CancellationToken cancelToken)
    {
        using var client = CreateHttpClient(headers, timeout);

        using var head = new HttpRequestMessage(HttpMethod.Head, url);
        using var probe = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancelToken)
            .ConfigureAwait(false);

        // Some CDNs reject HEAD — fall back to GET headers only.
        long? length = null;
        var acceptsRanges = false;
        if (probe.IsSuccessStatusCode)
        {
            length = probe.Content.Headers.ContentLength;
            acceptsRanges = SupportsRanges(probe);
        }
        else
        {
            using var get = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancelToken)
                .ConfigureAwait(false);
            if (!get.IsSuccessStatusCode) return false;
            length = get.Content.Headers.ContentLength;
            acceptsRanges = SupportsRanges(get);
            // Do not consume body — abandon and re-request with Range.
        }

        if (!acceptsRanges || length is null || length.Value < MinBytesForParallel)
            return false;

        var total = length.Value;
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
                    using var partClient = CreateHttpClient(headers, timeout);
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(start, end);
                    using var resp = await partClient.SendAsync(
                        req, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);
                    if (resp.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK))
                        throw new InvalidOperationException($"Range download HTTP {(int)resp.StatusCode}");

                    // Guard: some proxies ignore Range and return the full body as 200.
                    if (resp.StatusCode == HttpStatusCode.OK
                        && resp.Content.Headers.ContentLength is long full
                        && full > (end - start + 1) * 2)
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
        // GitHub CDN often omits Accept-Ranges on HEAD; Content-Length alone is not enough —
        // caller still tries Range and falls back on failure.
        return response.Content.Headers.ContentLength is > MinBytesForParallel;
    }
}
