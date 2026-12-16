using Glance.Core;

namespace Glance.Capture;

/// <summary>
/// OCR 之后用主窗同款文本引擎重翻，让截图译文读起来像网易有道气泡一样顺口。
/// </summary>
internal static class CaptureTranslationPolish
{
    /// <summary>
    /// 有道已给出译文时，短/中等长度直接用，少一次 Bing/LLM（截图要效率）。
    /// 很长段落才后台润色，压「无所不能的创作」这类生硬机翻。
    /// </summary>
    public const int SkipPolishMaxSourceChars = 120;

    public static bool ShouldSkipPolish(IReadOnlyList<TranslationPair> pairs)
    {
        if (pairs.Count == 0) return true;

        var hasTarget = false;
        var sourceChars = 0;
        foreach (var p in pairs)
        {
            if (!string.IsNullOrWhiteSpace(p.Target))
                hasTarget = true;
            if (!string.IsNullOrWhiteSpace(p.Source))
                sourceChars += p.Source.Trim().Length;
        }

        if (!hasTarget) return false;
        // 图标名、README 一行、发行说明：有道 OCR-MT 通常够用。
        return sourceChars > 0 && sourceChars <= SkipPolishMaxSourceChars;
    }

    /// <summary>
    /// 多块带框区域：逐条重翻，保留布局；短句/单行：拼成一段再翻，语气更完整。
    /// </summary>
    public static bool PreferPerRegion(IReadOnlyList<TranslationPair> pairs)
    {
        var boxed = 0;
        foreach (var p in pairs)
        {
            if (p.Bounds is not null && !string.IsNullOrWhiteSpace(p.Source))
                boxed++;
        }
        return boxed >= 2;
    }

    public static string JoinOcrSources(IReadOnlyList<TranslationPair> pairs)
    {
        var parts = new List<string>();
        foreach (var p in pairs)
        {
            var s = (p.Source ?? "").Trim();
            if (s.Length > 0) parts.Add(s);
        }
        if (parts.Count == 0) return "";
        if (parts.Count == 1) return parts[0];

        // 英文词之间空格；纯中日韩相邻则直接拼接。
        var sb = new System.Text.StringBuilder(parts[0]);
        for (var i = 1; i < parts.Count; i++)
        {
            var prev = parts[i - 1];
            var next = parts[i];
            if (NeedsSpace(prev, next))
                sb.Append(' ');
            sb.Append(next);
        }
        return sb.ToString();
    }

    public static TranslationResponse ApplySingleTarget(
        TranslationResponse response,
        string source,
        string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return response;

        TranslationBounds? bounds = null;
        foreach (var p in response.Pairs)
        {
            if (p.Bounds is not null)
            {
                bounds = p.Bounds;
                break;
            }
        }

        return new TranslationResponse
        {
            RenderedImageBase64 = response.RenderedImageBase64,
            Pairs =
            [
                new TranslationPair
                {
                    Source = source,
                    Target = target.Trim(),
                    Bounds = bounds,
                },
            ],
        };
    }

    public static TranslationResponse ApplyPerRegionTargets(
        TranslationResponse response,
        IReadOnlyList<string?> targets)
    {
        if (targets.Count != response.Pairs.Count)
            return response;

        var next = new List<TranslationPair>(response.Pairs.Count);
        for (var i = 0; i < response.Pairs.Count; i++)
        {
            var p = response.Pairs[i];
            var polished = targets[i];
            next.Add(new TranslationPair
            {
                Source = p.Source,
                Target = string.IsNullOrWhiteSpace(polished) ? p.Target : polished.Trim(),
                Bounds = p.Bounds,
            });
        }

        return new TranslationResponse
        {
            RenderedImageBase64 = response.RenderedImageBase64,
            Pairs = next,
        };
    }

    private static bool NeedsSpace(string prev, string next)
    {
        if (prev.Length == 0 || next.Length == 0) return false;
        return !IsCjk(prev[^1]) || !IsCjk(next[0]);
    }

    private static bool IsCjk(char c)
        => c is (>= '\u3040' and <= '\u30FF')
            or (>= '\u3400' and <= '\u9FFF')
            or (>= '\uF900' and <= '\uFAFF');
}
