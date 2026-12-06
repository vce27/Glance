namespace Glance.Core;

public static class TextScript
{
    public static bool LooksChinese(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
            if (IsCjk(ch)) return true;
        return false;
    }

    public static bool IsCjk(char c)
        => c is >= '\u4E00' and <= '\u9FFF'
            or >= '\u3400' and <= '\u4DBF'
            or >= '\uF900' and <= '\uFAFF';
}
