namespace Glance.Core;

public static class TextScript
{
    /// <summary>True if any CJK ideograph is present (legacy / loose check).</summary>
    public static bool LooksChinese(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
            if (IsCjk(ch)) return true;
        return false;
    }

    /// <summary>Count of CJK ideographs (用于主窗旁注拼音长度门槛).</summary>
    public static int CountCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var n = 0;
        foreach (var ch in text)
            if (IsCjk(ch)) n++;
        return n;
    }

    /// <summary>
    /// Youdao-like primary language for 英汉互译: Chinese vs English.
    /// Weights CJK vs Latin letters; light Chinese mixed into English still counts as Chinese
    /// when CJK is at least ~25% of letter-like chars (e.g. "OK了吗").
    /// </summary>
    public static string DetectPrimaryLang(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "en";

        var cjk = 0;
        var latin = 0;
        foreach (var ch in text)
        {
            if (IsCjk(ch)) cjk++;
            else if (IsLatinLetter(ch)) latin++;
        }

        if (cjk == 0 && latin == 0) return "en";
        // Prefer Chinese when CJK is meaningful relative to Latin (有道划词同款偏向).
        if (cjk > 0 && cjk * 3 >= latin)
            return "zh-CHS";
        return "en";
    }

    public static bool IsCjk(char c)
        => c is >= '\u4E00' and <= '\u9FFF'
            or >= '\u3400' and <= '\u4DBF'
            or >= '\uF900' and <= '\uFAFF';

    public static bool IsLatinLetter(char c)
        => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
            or (>= '\u00C0' and <= '\u024F'); // Latin-1 / extended
}
