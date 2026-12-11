namespace Glance.Core;

/// <summary>Youdao dictvoice — clear for EN/ZH headwords; not a general TTS (phrases often 500).</summary>
public static class YoudaoVoice
{
    public const int MaxDictChars = 40;

    /// <param name="type">1 = UK, 2 = US (also used for Chinese readings).</param>
    public static Uri UriFor(string text, int type = 2)
    {
        text = text.Trim();
        if (text.Length == 0) throw new ArgumentException("empty", nameof(text));
        return new Uri(
            "https://dict.youdao.com/dictvoice?audio="
            + Uri.EscapeDataString(text)
            + "&type=" + type);
    }

    /// <summary>
    /// Skip network when text is clearly a sentence — dictvoice returns 500 for most phrases,
    /// and waiting on that only delays SAPI fallback.
    /// </summary>
    public static bool ShouldTryDictVoice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.Length > MaxDictChars) return false;
        if (text.IndexOfAny(['.', '!', '?', '。', '！', '？', ';', '；', '…']) >= 0)
            return false;

        var spaces = 0;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) && ++spaces >= 2)
                return false; // 3+ tokens → usually not a dictionary entry
        }
        return true;
    }

    /// <summary>
    /// Download mp3 when Youdao has the entry. Returns null on skip / 4xx/5xx / empty / network error
    /// so callers can fall back to local SAPI.
    /// </summary>
    public static async Task<byte[]?> TryDownloadAsync(
        string text, HttpClient http, int type = 2, CancellationToken ct = default)
    {
        if (!ShouldTryDictVoice(text)) return null;
        text = text.Trim();

        try
        {
            using var resp = await http.GetAsync(UriFor(text, type), HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            // Tiny payloads are error pages / empty stubs, not playable audio.
            return bytes.Length >= 256 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }
}
