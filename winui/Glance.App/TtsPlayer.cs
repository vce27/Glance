using System.Runtime.InteropServices.WindowsRuntime;
using Glance.Core;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Glance.App;

/// <summary>
/// Shared TTS: try Youdao dictvoice (headwords), else local SAPI.
/// Used by main window, 划词 popup, and 生词本 — one policy, no triplicated HttpClient/stream.
/// UI-thread affinity for Start/Stop/Dispose; HTTP/SAPI awaits may resume on threadpool,
/// so generation + disposed gates are cross-thread safe.
/// </summary>
public sealed class TtsPlayer : IDisposable
{
    private readonly MediaPlayer _player = new();
    private readonly SpeechSynthesizer _synth = new();
    /// <summary>Follows the user's proxy settings (same policy as translation/OCR).</summary>
    private readonly ProxiedHttp _http = new();
    private IRandomAccessStream? _stream;
    private int _generation;
    private volatile bool _disposed;

    public TtsPlayer()
    {
        _player.MediaEnded += (_, _) =>
        {
            if (!_disposed) MediaEnded?.Invoke();
        };
        _player.MediaFailed += (_, args) =>
        {
            if (!_disposed) MediaFailed?.Invoke(args.ErrorMessage);
        };
    }

    public event Action? MediaEnded;
    public event Action<string?>? MediaFailed;

    public async Task PlayAsync(
        string text,
        string? speechLocale = null,
        int youdaoType = 2,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        text = text.Trim();
        if (text.Length == 0) return;

        var gen = Interlocked.Increment(ref _generation);
        StopPlayback();

        ct.ThrowIfCancellationRequested();
        var http = _http.Get(
            AppServices.Current?.Store.LoadSettings() ?? new TranslatorSettings(),
            configure: client => client.Timeout = TimeSpan.FromSeconds(2.5));
        var mp3 = await YoudaoVoice.TryDownloadAsync(text, http, youdaoType, ct);
        if (_disposed || gen != Volatile.Read(ref _generation)) return;

        if (mp3 is { Length: > 0 })
        {
            var mem = new InMemoryRandomAccessStream();
            await mem.WriteAsync(mp3.AsBuffer());
            if (_disposed || gen != Volatile.Read(ref _generation))
            {
                mem.Dispose();
                return;
            }
            _stream = mem;
            _player.Source = MediaSource.CreateFromStream(mem, "audio/mpeg");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(speechLocale))
                TrySelectVoice(speechLocale);
            var stream = await _synth.SynthesizeTextToStreamAsync(text);
            if (_disposed || gen != Volatile.Read(ref _generation))
            {
                stream.Dispose();
                return;
            }
            _stream = stream;
            _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
        }

        if (_disposed || gen != Volatile.Read(ref _generation)) return;
        _player.Play();
    }

    public void Stop()
    {
        if (_disposed) return;
        Interlocked.Increment(ref _generation);
        StopPlayback();
    }

    private void StopPlayback()
    {
        try { _player.Pause(); } catch { /* ignore */ }
        _player.Source = null;
        _stream?.Dispose();
        _stream = null;
    }

    private void TrySelectVoice(string voiceLang)
    {
        try
        {
            var voice = SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => v.Language.StartsWith(voiceLang, StringComparison.OrdinalIgnoreCase))
                ?? SpeechSynthesizer.AllVoices
                    .FirstOrDefault(v => v.Language.StartsWith(voiceLang.Split('-')[0], StringComparison.OrdinalIgnoreCase));
            if (voice is not null)
                _synth.Voice = voice;
        }
        catch { /* keep default */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _generation);
        StopPlayback();
        _player.Dispose();
        _synth.Dispose();
        // ProxiedHttp clients are intentionally not disposed (in-flight requests may share them).
    }
}
