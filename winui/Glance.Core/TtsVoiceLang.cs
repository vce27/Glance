namespace Glance.Core;

/// <summary>
/// Pick SAPI / speech locale from UI language combo + actual text.
/// When UI says「中文」but the box holds English (common after 英汉互译), follow the text.
/// </summary>
public static class TtsVoiceLang
{
    private static readonly Dictionary<string, string> LocaleMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-CHS"] = "zh-CN",
        ["zh-CN"] = "zh-CN",
        ["zh"] = "zh-CN",
        ["zh-Hans"] = "zh-CN",
        ["zh-CHT"] = "zh-TW",
        ["zh-TW"] = "zh-TW",
        ["zh-Hant"] = "zh-TW",
        ["en"] = "en-US",
        ["en-US"] = "en-US",
        ["en-GB"] = "en-GB",
        ["ja"] = "ja-JP",
        ["ko"] = "ko-KR",
        ["fr"] = "fr-FR",
        ["de"] = "de-DE",
        ["ru"] = "ru-RU",
        ["es"] = "es-ES",
    };

    /// <summary>
    /// Resolve UI lang key (may be auto) against text script. <paramref name="preferContent"/>
    /// flips EN/ZH when the preferred target disagrees with the spoken text.
    /// </summary>
    public static string ResolveKey(string? uiLang, string? text, bool preferContent = true)
    {
        var key = string.IsNullOrWhiteSpace(uiLang) || LangResolve.IsAuto(uiLang)
            ? TextScript.DetectPrimaryLang(text)
            : uiLang.Trim();

        // Empty box: keep UI key — LooksChinese("") is false and would wrongly flip ZH→EN.
        if (!preferContent || string.IsNullOrWhiteSpace(text)) return key;

        if (LangResolve.IsZhFamily(key) && !TextScript.LooksChinese(text))
            return "en";
        if (LangResolve.IsEn(key) && TextScript.LooksChinese(text))
            return "zh-CHS";
        return key;
    }

    public static string ToSpeechLocale(string? uiKey)
    {
        if (string.IsNullOrWhiteSpace(uiKey)) return "zh-CN";
        return LocaleMap.GetValueOrDefault(uiKey.Trim(), "zh-CN");
    }

    /// <summary>UI lang + text → SAPI locale (shared by main / 划词 / 生词本).</summary>
    public static string ResolveLocale(string? uiLang, string? text, bool preferContent = true)
        => ToSpeechLocale(ResolveKey(uiLang, text, preferContent));
}
