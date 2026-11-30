namespace Glance.Core;

/// <summary>Youdao dictvoice URLs — clearer than local SAPI for EN/ZH headwords.</summary>
public static class YoudaoVoice
{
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
}
