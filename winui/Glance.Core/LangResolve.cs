namespace Glance.Core;

/// <summary>
/// Youdao-style 英汉互译 (matches 有道智云: to=auto → 默认中文，原文中文则译英文).
/// Source「自动检测」+ preferred EN/ZH target: detect script and flip when it matches the target,
/// so users never manually swap for Chinese↔English.
/// </summary>
public static class LangResolve
{
    public static (string From, string To) Resolve(string? from, string? to, string? text)
    {
        from = Canonical(from, defaultIfEmpty: "auto");
        to = Canonical(to, defaultIfEmpty: "zh-CHS");
        if (IsAuto(to)) to = "zh-CHS";

        if (!IsAuto(from))
            return (from, to);

        var detected = TextScript.DetectPrimaryLang(text);

        // Same as Youdao to=auto: Chinese source → English; English source → Chinese
        // when the UI preferred target is in the EN/ZH pair.
        if (IsZhFamily(to) || IsEn(to))
        {
            if (IsZhFamily(detected))
                return (detected, "en");
            return (detected, "zh-CHS");
        }

        // Other targets (ja/ko/…): keep preference; leave from=auto for Bing/LLM detect.
        return ("auto", to);
    }

    /// <summary>
    /// Image OCR has no text yet. Youdao img API: from=auto&amp;to=auto enables server-side 英汉互译.
    /// </summary>
    public static (string From, string To) ResolveForImage(string? from, string? to)
    {
        from = Canonical(from, defaultIfEmpty: "auto");
        to = Canonical(to, defaultIfEmpty: "zh-CHS");
        if (IsAuto(to)) to = "zh-CHS";

        if (!IsAuto(from))
            return (from, to);

        if (IsZhFamily(to) || IsEn(to))
            return ("auto", "auto");

        return ("auto", to);
    }

    public static bool IsAuto(string? code)
        => string.IsNullOrWhiteSpace(code)
           || string.Equals(code.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    public static bool IsZhFamily(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var c = Canonical(code, defaultIfEmpty: "");
        return c is "zh-CHS" or "zh-CHT";
    }

    public static bool IsEn(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var c = Canonical(code, defaultIfEmpty: "");
        return c is "en" or "en-GB";
    }

    /// <summary>Trim + known-code casing so Bing/Youdao MapLang switches match.</summary>
    public static string Canonical(string? code, string defaultIfEmpty = "auto")
    {
        if (string.IsNullOrWhiteSpace(code)) return defaultIfEmpty;
        var c = code.Trim();
        if (c.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        if (c.Equals("zh-CHS", StringComparison.OrdinalIgnoreCase)
            || c.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)
            || c.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || c.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase))
            return "zh-CHS";
        if (c.Equals("zh-CHT", StringComparison.OrdinalIgnoreCase)
            || c.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
            || c.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase))
            return "zh-CHT";
        if (c.Equals("en", StringComparison.OrdinalIgnoreCase)
            || c.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            return "en";
        if (c.Equals("en-GB", StringComparison.OrdinalIgnoreCase)) return "en-GB";
        if (c.Equals("ja", StringComparison.OrdinalIgnoreCase)) return "ja";
        if (c.Equals("ko", StringComparison.OrdinalIgnoreCase)) return "ko";
        if (c.Equals("fr", StringComparison.OrdinalIgnoreCase)) return "fr";
        if (c.Equals("de", StringComparison.OrdinalIgnoreCase)) return "de";
        if (c.Equals("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
        if (c.Equals("es", StringComparison.OrdinalIgnoreCase)) return "es";
        return c;
    }
}
