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

    /// <summary>
    /// 逐区域润色只翻「像句子」的长文本（≥24 字符）。图标 OCR 噪声（"L"）、短按钮/标题
    /// 保留有道译文：Bing 会把 "Hermes" 当成品牌「爱马仕」，把 "L" 翻成莫名其妙的字。
    /// </summary>
    public const int MinPolishRegionSourceChars = 24;

    public static bool ShouldPolishRegion(TranslationPair p)
    {
        var src = (p.Source ?? "").Trim();
        if (src.Length == 0) return false;
        var tgt = (p.Target ?? "").Trim();
        var letters = 0;
        foreach (var ch in src)
        {
            if (char.IsLetter(ch)) letters++;
        }
        // Missing target must be filled even for short labels.
        if (tgt.Length == 0) return letters >= 2;
        // Icon misread as a letter and returned unchanged — never send to MT.
        if (string.Equals(src, tgt, StringComparison.OrdinalIgnoreCase)) return false;
        return src.Length >= MinPolishRegionSourceChars && letters >= 4;
    }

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

        // 带列表符时换行拼接，保留 • 结构给机翻/回填（有道对照同款）。
        if (parts.Exists(p => TryGetListMarker(p) is not null))
            return string.Join("\n", parts);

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

        var boxes = response.Pairs.Where(p => !string.IsNullOrWhiteSpace(p.Source)).Select(p => p.Bounds).ToList();
        TranslationBounds? bounds = null;
        if (boxes.Count > 0 && boxes.All(b => b is { Width: > 0, Height: > 0 }))
        {
            var left = boxes.Min(b => b!.X);
            var top = boxes.Min(b => b!.Y);
            bounds = new TranslationBounds
            {
                X = left, Y = top,
                Width = boxes.Max(b => b!.X + b.Width) - left,
                Height = boxes.Max(b => b!.Y + b.Height) - top,
            };
        }

        return new TranslationResponse
        {
            RenderedImageBase64 = response.RenderedImageBase64,
            Pairs =
            [
                new TranslationPair
                {
                    Source = source,
                    Target = PreserveListMarkers(source, target),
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
            var raw = string.IsNullOrWhiteSpace(polished) ? p.Target : polished.Trim();
            next.Add(new TranslationPair
            {
                Source = p.Source,
                Target = PreserveListMarkers(p.Source, raw),
                Bounds = p.Bounds,
            });
        }

        return new TranslationResponse
        {
            RenderedImageBase64 = response.RenderedImageBase64,
            Pairs = next,
        };
    }

    /// <summary>
    /// 机翻常丢掉行首 •/- 等列表符；按原文行回填，贴近有道对照。
    /// </summary>
    public static string PreserveListMarkers(string? source, string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return target ?? "";
        if (string.IsNullOrWhiteSpace(source)) return target.Trim();

        var srcLines = SplitLines(source);
        var tgtLines = SplitLines(target);
        if (srcLines.Length == 0) return target.Trim();

        if (srcLines.Length == tgtLines.Length)
        {
            for (var i = 0; i < srcLines.Length; i++)
                tgtLines[i] = EnsureLeadingMarker(srcLines[i], tgtLines[i]);
            return string.Join("\n", tgtLines);
        }

        // 行数不一致：至少保住整段行首；其余按「有列表符的原文行」顺序补到尚无符的译文行。
        if (tgtLines.Length == 1)
            return EnsureLeadingMarker(srcLines[0], tgtLines[0]);

        var markers = new Queue<string>();
        foreach (var line in srcLines)
        {
            var m = TryGetListMarker(line);
            if (m is not null) markers.Enqueue(m);
        }

        if (markers.Count == 0)
            return target.Trim();

        for (var i = 0; i < tgtLines.Length; i++)
        {
            if (markers.Count == 0) break;
            if (string.IsNullOrWhiteSpace(tgtLines[i])) continue;
            if (TryGetListMarker(tgtLines[i]) is not null) continue;
            // 跳过首行标题（原文首行无列表符时）
            if (i == 0 && TryGetListMarker(srcLines[0]) is null)
                continue;
            tgtLines[i] = markers.Dequeue() + tgtLines[i].Trim();
        }

        return string.Join("\n", tgtLines);
    }

    public static List<TranslationPair> PreserveListMarkersOnPairs(IReadOnlyList<TranslationPair> pairs)
    {
        var next = new List<TranslationPair>(pairs.Count);
        foreach (var p in pairs)
        {
            next.Add(new TranslationPair
            {
                Source = p.Source,
                Target = PreserveListMarkers(p.Source, p.Target),
                Bounds = p.Bounds,
            });
        }
        return next;
    }

    /// <summary>行首列表符（含尾随空白），如 "• " / "- "。</summary>
    public static string? TryGetListMarker(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;
        var s = line.AsSpan().TrimStart();
        if (s.IsEmpty) return null;

        if (s[0] is '•' or '·' or '●' or '○' or '▪' or '▫' or '▸' or '►')
        {
            var len = 1;
            while (len < s.Length && char.IsWhiteSpace(s[len])) len++;
            return len > 1 ? s[..len].ToString() : "• ";
        }

        if (s.Length >= 2 && s[0] is '-' or '*' or '–' or '—' && char.IsWhiteSpace(s[1]))
            return s[..2].ToString();

        return null;
    }

    private static string EnsureLeadingMarker(string sourceLine, string targetLine)
    {
        var marker = TryGetListMarker(sourceLine);
        var t = targetLine.Trim();
        if (marker is null) return t;
        if (t.Length == 0) return marker.TrimEnd();
        if (TryGetListMarker(t) is not null) return t;
        return marker + t;
    }

    private static string[] SplitLines(string text)
        => text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n', StringSplitOptions.None);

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
