using System.Drawing;
using System.Windows.Forms;
using Glance.Core;

namespace Glance.Capture;

public sealed class CaptureSessionResult
{
    public bool Cancelled { get; init; }
    public TranslationResponse? Translation { get; init; }
    public string? CopiedText { get; init; }
    /// <summary>User chose「送入主窗」— fill MainPage Input/Output.</summary>
    public bool ApplyToMain { get; init; }
    /// <summary>OCR-copy mode wrote the clipboard; do not show or fill the main window.</summary>
    public bool ClipboardOnly { get; init; }
}

/// <summary>
/// Orchestrates cursor-monitor capture → selection → Youdao OCR,
/// then polishes targets with the same Bing/LLM engine as the main window.
/// Runs WinForms overlay on an STA thread.
/// </summary>
public sealed class CaptureService
{
    private readonly YoudaoClient _youdao;
    private readonly ConfigStore _store;
    private readonly BingTranslateClient _bing;
    private readonly LlmTranslateClient _llm;
    private int _busy;
    private readonly TranslationCache<TranslationResponse> _cache = new(32);

    public event Action<TranslationResponse>? TranslationCompleted;

    public CaptureService(
        YoudaoClient youdao,
        ConfigStore store,
        BingTranslateClient? bing = null,
        LlmTranslateClient? llm = null)
    {
        _youdao = youdao;
        _store = store;
        _bing = bing ?? new BingTranslateClient();
        _llm = llm ?? new LlmTranslateClient();
    }

    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>Raised when the overlay toggles compare mode so the main settings UI can stay in sync.</summary>
    public event Action<bool>? ComparePreferenceChanged;

    public Task<CaptureSessionResult> RunAsync(CaptureMode mode, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return Task.FromResult(new CaptureSessionResult { Cancelled = true });

        var tcs = new TaskCompletionSource<CaptureSessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                var settings = _store.LoadSettings();
                // Cover the whole virtual desktop so a selection can start on one monitor and end on another.
                var snapshot = MonitorCapture.CaptureVirtualDesktop();

                using var overlay = new CaptureOverlayForm(snapshot);
                overlay.ShowCompareOverlay = settings.ShowCompareOverlay;
                overlay.ToolbarOpacity = settings.ToolbarOpacity;
                overlay.CompareOverlayChanged += show =>
                {
                    try
                    {
                        _store.Update(s => s.ShowCompareOverlay = show);
                        ComparePreferenceChanged?.Invoke(show);
                    }
                    catch { /* ignore */ }
                };
                using var pulse = new AutoResetEvent(false);
                void OnChanged(object? _, EventArgs __) => pulse.Set();
                overlay.Changed += OnChanged;
                overlay.FormClosed += OnChanged;

                overlay.Show();
                Application.DoEvents();

                TranslationResponse? lastTranslation = null;

                while (!overlay.IsDisposed)
                {
                    WaitOverlay(overlay, pulse, () => overlay.Result is not null || overlay.IsDisposed, ct);

                    if (overlay.IsDisposed)
                        break;

                    if (overlay.Result is null || overlay.Result.Kind == CaptureOverlayResultKind.Cancelled)
                    {
                        // Dismiss without「送入主窗」— leave main pane untouched.
                        tcs.TrySetResult(new CaptureSessionResult { Cancelled = true });
                        return;
                    }

                    var sel = overlay.Result.Selection;
                    // Overlay client coordinates map 1:1 onto the virtual-desktop snapshot bitmap.
                    var png = MonitorCapture.CropToPng(snapshot.Bitmap, sel);

                    overlay.ShowLoading(mode == CaptureMode.CopyText ? "识别中…" : "识别并翻译中…");
                    Application.DoEvents();

                    TranslationResponse response;
                    try
                    {
                        // 先出有道结果（原图换字），需要时再后台润色——不再卡「润色译文…」。
                        var key = TranslationCache<TranslationResponse>.Key("image:" + mode, png, settings);
                        if (_cache.TryGet(key, out var cached))
                            response = cached;
                        else
                        {
                            response = TranslateWhilePumping(overlay, pulse, png, settings, ct,
                                polishTargets: mode == CaptureMode.Translate);
                            if (response.Pairs.Count > 0) _cache.Put(key, response);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (overlay.Result?.Kind == CaptureOverlayResultKind.ClipboardDone)
                        {
                            tcs.TrySetResult(new CaptureSessionResult
                            {
                                CopiedText = overlay.Result.ClipboardText, ClipboardOnly = true,
                            });
                            return;
                        }
                        tcs.TrySetResult(new CaptureSessionResult { Cancelled = true });
                        return;
                    }
                    catch (Exception ex)
                    {
                        overlay.ShowFailure(ex switch
                        {
                            TimeoutException => "请求超时",
                            HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "服务请求过于频繁",
                            HttpRequestException => "无法连接翻译服务",
                            _ => "识别请求失败",
                        });
                        continue;
                    }

                    if (response.Pairs.Count == 0)
                    {
                        overlay.ShowFailure("未识别到文字");
                        continue;
                    }
                    lastTranslation = response;
                    if (mode == CaptureMode.Translate)
                        try { TranslationCompleted?.Invoke(response); } catch { /* history must not interrupt capture */ }

                    if (mode == CaptureMode.CopyText)
                    {
                        var text = string.Join("\n", response.Pairs
                            .Select(p => p.Source)
                            .Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            try { Clipboard.SetText(text); }
                            catch (Exception ex) { throw new IOException("写入剪贴板失败，请重试。", ex); }
                        }
                        overlay.Finish(CaptureOverlayResultKind.Cancelled);
                        tcs.TrySetResult(new CaptureSessionResult
                        {
                            CopiedText = text,
                            ClipboardOnly = true,
                            Cancelled = false,
                        });
                        return;
                    }

                    // TranslateWhilePumping 已在有道返回后立刻 ShowTranslatedResult；
                    // 若跳过润色则这里再铺一次，保证路径一致。
                    if (!overlay.IsShowingResult)
                        overlay.ShowTranslatedResult(DecodeImagePayload(response.RenderedImageBase64), response.Pairs);

                    WaitOverlay(overlay, pulse,
                        () => overlay.IsDisposed || !overlay.IsShowingResult || overlay.Result is not null,
                        ct);

                    if (overlay.Result?.Kind == CaptureOverlayResultKind.ClipboardDone)
                    {
                        // Overlay may close before carrying text (older paths) — fall back to OcrTextForMain.
                        var copied = overlay.Result?.ClipboardText;
                        if (string.IsNullOrWhiteSpace(copied)) copied = overlay.OcrTextForMain;
                        tcs.TrySetResult(new CaptureSessionResult
                        {
                            CopiedText = copied,
                            ClipboardOnly = true,
                        });
                        return;
                    }

                    // Toolbar copy: Kind=SendToMain (legacy name). Prefer explicit kind only —
                    // do not infer from OcrTextForMain leftovers after Esc/dispose.
                    if (overlay.Result?.Kind == CaptureOverlayResultKind.SendToMain)
                    {
                        var text = overlay.OcrTextForMain;
                        if (string.IsNullOrWhiteSpace(text) && lastTranslation is not null)
                        {
                            text = string.Join("\n", lastTranslation.Pairs
                                .Select(p => !string.IsNullOrWhiteSpace(p.Source) ? p.Source : p.Target)
                                .Where(s => !string.IsNullOrWhiteSpace(s)));
                        }
                        tcs.TrySetResult(new CaptureSessionResult
                        {
                            CopiedText = text ?? "",
                            Translation = lastTranslation,
                            // Fill main pane when useful; AppServices only restores the HWND
                            // if it was already shown (tray stays in tray).
                            ApplyToMain = true,
                            ClipboardOnly = false,
                            Cancelled = false,
                        });
                        return;
                    }

                    if (overlay.IsDisposed)
                        break;

                    if (overlay.Result?.Kind == CaptureOverlayResultKind.Cancelled)
                    {
                        tcs.TrySetResult(new CaptureSessionResult { Cancelled = true });
                        return;
                    }

                    if (overlay.Result?.Kind == CaptureOverlayResultKind.Selection)
                        continue;

                    break;
                }

                tcs.TrySetResult(new CaptureSessionResult { Cancelled = true });
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
                try
                {
                    // Overlay uses Cursors.Cross; reset before the STA thread dies
                    // so the desktop does not keep a stuck/invisible capture cursor.
                    Cursor.Current = Cursors.Default;
                    Application.UseWaitCursor = false;
                }
                catch { /* ignore */ }
                try { Application.ExitThread(); } catch { /* ignore */ }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Name = "glance-capture";
        thread.Start();
        return tcs.Task;
    }

    /// <summary>
    /// Youdao first (show in-place ASAP), optional Bing/LLM polish in background.
    /// STA pump stays alive so Esc / 对比 still work during polish.
    /// </summary>
    private TranslationResponse TranslateWhilePumping(
        CaptureOverlayForm overlay,
        AutoResetEvent pulse,
        byte[] png,
        TranslatorSettings settings,
        CancellationToken ct,
        bool polishTargets)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        // 有道英汉互译：自动+中/英时交给服务端 to=auto，避免中文界面翻成中文。
        var (from, to) = LangResolve.ResolveForImage(settings.FromLang, settings.ToLang);
        TranslationResponse ocr;
        using (var request = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
        {
            request.CancelAfter(TimeSpan.FromSeconds(15));
            var task = _youdao.TranslateImageAsync(png, "capture.png", "image/png", from, to, settings, ct: request.Token);
            try
            {
                PumpUntilDone(overlay, pulse, task, request, ct);
                ocr = task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested && !linked.IsCancellationRequested
                && !overlay.IsDisposed && overlay.Result?.Kind != CaptureOverlayResultKind.Cancelled)
            {
                throw new TimeoutException("识别请求超时");
            }
        }
        System.Diagnostics.Debug.WriteLine($"Screenshot OCR: {timer.ElapsedMilliseconds} ms");
        // 有道/机翻常丢行首 •；按原文回填后再上屏。
        ocr = WithPreservedListMarkers(ocr);
        if (!polishTargets)
            return ocr;

        // 立刻原图换字——体感跟有道一样快；润色不再挡首屏。
        overlay.ShowTranslatedResult(DecodeImagePayload(ocr.RenderedImageBase64), ocr.Pairs);
        Application.DoEvents();

        // 有道返回了可用的整图排版（原图版式 + 译文）时，以它为准：再润色会让文字和
        // 版式图对不上，还得逐框重绘（换行/按钮/图标都会走样）。只有排版图不可用时
        // 才落到逐框文字重绘 + Bing/LLM 润色。
        if (ocr.Pairs.Count == 0 || overlay.HasUsableLayoutImage || CaptureTranslationPolish.ShouldSkipPolish(ocr.Pairs))
            return ocr;

        using var polishTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var polish = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, polishTimeout.Token);
        timer.Restart();
        try
        {
            var polished = WithPreservedListMarkers(
                PolishWhilePumping(overlay, pulse, ocr, settings, polish, ct));
            if (overlay.IsDisposed || !overlay.IsShowingResult)
                return ocr;
            // 用户已在看有道结果；润色好了再悄悄换上。
            overlay.ShowTranslatedResult(DecodeImagePayload(polished.RenderedImageBase64), polished.Pairs);
            Application.DoEvents();
            return polished;
        }
        catch (OperationCanceledException) when (polishTimeout.IsCancellationRequested && !linked.IsCancellationRequested
            && !overlay.IsDisposed && overlay.Result?.Kind != CaptureOverlayResultKind.Cancelled && !ct.IsCancellationRequested)
        {
            return ocr;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Bing/LLM 失败时保留有道 OCR 译文，不打断截图流程。
            return ocr;
        }
        finally { System.Diagnostics.Debug.WriteLine($"Screenshot polish: {timer.ElapsedMilliseconds} ms"); }
    }

    private TranslationResponse PolishWhilePumping(
        CaptureOverlayForm overlay,
        AutoResetEvent pulse,
        TranslationResponse ocr,
        TranslatorSettings settings,
        CancellationTokenSource linked,
        CancellationToken ct)
    {
        if (CaptureTranslationPolish.PreferPerRegion(ocr.Pairs))
        {
            using var concurrency = new SemaphoreSlim(4);
            async Task<string?> TranslateRegion(string src)
            {
                await concurrency.WaitAsync(linked.Token).ConfigureAwait(false);
                try { return await TranslateTextTask(src, settings, linked.Token).ConfigureAwait(false); }
                finally { concurrency.Release(); }
            }
            var tasks = new Task<string?>[ocr.Pairs.Count];
            for (var i = 0; i < ocr.Pairs.Count; i++)
            {
                var pair = ocr.Pairs[i];
                var src = pair.Source;
                tasks[i] = string.IsNullOrWhiteSpace(src) || !CaptureTranslationPolish.ShouldPolishRegion(pair)
                    ? Task.FromResult<string?>(null)
                    : TranslateRegion(src);
            }

            var all = Task.WhenAll(tasks);
            PumpUntilDone(overlay, pulse, all, linked, ct);
            var targets = all.GetAwaiter().GetResult();
            return CaptureTranslationPolish.ApplyPerRegionTargets(ocr, targets);
        }

        var joined = CaptureTranslationPolish.JoinOcrSources(ocr.Pairs);
        if (string.IsNullOrWhiteSpace(joined))
            return ocr;

        var polishTask = TranslateTextTask(joined, settings, linked.Token);
        PumpUntilDone(overlay, pulse, polishTask, linked, ct);
        var polished = polishTask.GetAwaiter().GetResult();
        return CaptureTranslationPolish.ApplySingleTarget(ocr, joined, polished ?? "");
    }

    private Task<string?> TranslateTextTask(string text, TranslatorSettings settings, CancellationToken ct)
    {
        var (from, to) = LangResolve.Resolve(settings.FromLang, settings.ToLang, text);
        var task = settings.TextTranslateEngine == TextTranslateEngine.Llm
            ? _llm.TranslateAsync(text, from, to, settings, ct)
            : _bing.TranslateAsync(text, from, to, settings, ct);
        return AwaitTranslatedText(task);
    }

    private static async Task<string?> AwaitTranslatedText(Task<TextTranslationResult> task)
    {
        try
        {
            var r = await task.ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(r.TranslatedText) ? null : r.TranslatedText;
        }
        catch
        {
            return null;
        }
    }

    private static TranslationResponse WithPreservedListMarkers(TranslationResponse response)
        => new()
        {
            RenderedImageBase64 = response.RenderedImageBase64,
            Pairs = CaptureTranslationPolish.PreserveListMarkersOnPairs(response.Pairs),
        };

    private static void PumpUntilDone(
        CaptureOverlayForm overlay,
        AutoResetEvent pulse,
        Task task,
        CancellationTokenSource linked,
        CancellationToken ct)
    {
        while (!task.IsCompleted)
        {
            Application.DoEvents();
            if (overlay.IsDisposed || overlay.Result?.Kind == CaptureOverlayResultKind.Cancelled)
            {
                linked.Cancel();
                try { task.GetAwaiter().GetResult(); }
                catch { /* cancelled / faulted */ }
                throw new OperationCanceledException();
            }
            if (ct.IsCancellationRequested)
            {
                linked.Cancel();
                overlay.Finish(CaptureOverlayResultKind.Cancelled);
                try { task.GetAwaiter().GetResult(); }
                catch { /* cancelled */ }
                throw new OperationCanceledException(ct);
            }
            pulse.WaitOne(16);
        }
    }

    private static void WaitOverlay(
        CaptureOverlayForm overlay,
        AutoResetEvent pulse,
        Func<bool> done,
        CancellationToken ct)
    {
        while (!done())
        {
            Application.DoEvents();
            if (ct.IsCancellationRequested)
            {
                overlay.Finish(CaptureOverlayResultKind.Cancelled);
                return;
            }
            pulse.WaitOne(16);
        }
    }

    private static byte[]? DecodeImagePayload(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        var data = payload;
        var comma = data.IndexOf(',');
        if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            data = data[(comma + 1)..];
        try { return Convert.FromBase64String(data); }
        catch { return null; }
    }
}
