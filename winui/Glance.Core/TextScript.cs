namespace Glance.Core;

public static class TextScript
{
    public static bool LooksChinese(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
            if (ch is >= '\u4e00' and <= '\u9fff') return true;
        return false;
    }
}
