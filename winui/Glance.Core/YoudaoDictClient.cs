using System.Text.Json;
using System.Text.RegularExpressions;

namespace Glance.Core;

public sealed class DictSense
{
    public string Pos { get; init; } = "";
    public string Meaning { get; init; } = "";
}

public sealed class DictLookup
{
    public string Headword { get; init; } = "";
    /// <summary>Display line, e.g. "英 /…/  美 /…/".</summary>
    public string Phonetic { get; init; } = "";
    public string UkPhone { get; init; } = "";
    public string UsPhone { get; init; } = "";
    public IReadOnlyList<DictSense> Senses { get; init; } = [];
    public IReadOnlyList<string> Alternatives { get; init; } = [];
}

/// <summary>Best-effort dict lookup via Youdao JSON (phonetic + senses).</summary>
public sealed class YoudaoDictClient
{
    private readonly ProxiedHttp _http = new();

    private static readonly Regex WordLike = new(@"^[\p{L}\p{M}\p{N}'’.\-]+$", RegexOptions.Compiled);
    private static readonly Regex BracketLabel = new(@"\[(.+?)\]", RegexOptions.Compiled);

    public async Task<DictLookup?> LookupAsync(
        string text,
        TranslatorSettings? settings = null,
        CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length is 0 or > 40) return null;
        if (text.Contains('\n') || text.Contains(' ') && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3)
            return null;
        if (!WordLike.IsMatch(text.Replace(" ", ""))) return null;

        // jsonapi_s mangles CJK queries; classic jsonapi returns ce / newhh for Chinese.
        var isCjk = text.Any(TextScript.IsCjk);
        var url = isCjk
            ? "https://dict.youdao.com/jsonapi?q=" + Uri.EscapeDataString(text)
            : "https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&q=" + Uri.EscapeDataString(text);

        settings ??= new TranslatorSettings();
        var http = _http.Get(settings, configure: c =>
        {
            c.Timeout = TimeSpan.FromSeconds(6);
            if (!c.DefaultRequestHeaders.UserAgent.Any())
                c.DefaultRequestHeaders.TryAddWithoutValidation(
                    "User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Glance");
            if (!c.DefaultRequestHeaders.Contains("Referer"))
                c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://dict.youdao.com/");
        });
        using var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return ParseRoot(doc.RootElement, text);
    }

    /// <summary>Parse a Youdao jsonapi payload (unit-testable without network).</summary>
    public static DictLookup? ParseRoot(JsonElement root, string text)
    {
        string? us = null, uk = null, phone = null, head = text;
        var senses = new List<DictSense>();
        var alts = new List<string>();

        if (TryWord(root, "ec", out var ec))
        {
            us = Str(ec, "usphone");
            uk = Str(ec, "ukphone");
            head = Phrase(ec) ?? text;
            CollectEcSenses(ec, senses);
        }

        if (TryWord(root, "ce", out var ce))
        {
            phone ??= Str(ce, "phone");
            head = Phrase(ce) ?? head;
            CollectCeSenses(ce, senses, alts);
        }

        if (root.TryGetProperty("simple", out var simple) &&
            simple.TryGetProperty("word", out var words) &&
            words.ValueKind == JsonValueKind.Array &&
            words.GetArrayLength() > 0)
        {
            var w = words[0];
            us ??= Str(w, "usphone");
            uk ??= Str(w, "ukphone");
            phone ??= Str(w, "phone");
            head = Phrase(w) ?? head;
        }

        // 现代汉语 / newhh — pinyin + Chinese gloss when CE is thin
        if (senses.Count == 0)
            CollectNewhh(root, ref phone, senses);

        CollectWebAlts(root, text, alts);

        var phonetic = FormatPhonetic(us, uk, phone);
        if (string.IsNullOrEmpty(phonetic) && senses.Count == 0 && alts.Count == 0)
            return null;

        return new DictLookup
        {
            Headword = head,
            Phonetic = phonetic,
            UkPhone = uk?.Trim() ?? "",
            UsPhone = us?.Trim() ?? "",
            Senses = senses
                .Select(s => new DictSense { Pos = s.Pos, Meaning = ShortenMeaning(s.Meaning, 4) })
                .Take(8)
                .ToList(),
            Alternatives = DedupPreserve(alts, text).Take(6).ToList(),
        };
    }

    private static string ShortenMeaning(string meaning, int maxParts)
    {
        if (string.IsNullOrWhiteSpace(meaning) || maxParts <= 0) return meaning;
        var parts = meaning.Split(['；', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length <= maxParts) return meaning.Trim();
        return string.Join("；", parts.Take(maxParts));
    }

    private static string FormatPhonetic(string? us, string? uk, string? phone)
    {
        // Match 有道划词: always label 英/美 when either side exists (even if IPA identical).
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(uk)) parts.Add($"英 /{uk.Trim()}/");
        if (!string.IsNullOrWhiteSpace(us)) parts.Add($"美 /{us.Trim()}/");
        if (parts.Count == 0 && !string.IsNullOrWhiteSpace(phone))
            parts.Add($"/{phone.Trim()}/");
        return string.Join("  ", parts);
    }

    private static void CollectEcSenses(JsonElement word, List<DictSense> senses)
    {
        if (!word.TryGetProperty("trs", out var trs) || trs.ValueKind != JsonValueKind.Array) return;
        foreach (var t in trs.EnumerateArray())
        {
            var pos = (Str(t, "pos") ?? "").Trim();
            var tran = Str(t, "tran");
            if (string.IsNullOrWhiteSpace(tran)) continue;
            if (tran.Contains("（姓氏）", StringComparison.Ordinal) || tran.StartsWith("【名】", StringComparison.Ordinal))
                continue;
            senses.Add(new DictSense { Pos = pos, Meaning = CleanHtml(tran.Trim()) });
        }
    }

    /// <summary>
    /// CE (汉英) shape — matches 有道「简明」:
    /// word.trs[].tr[].l.pos = "n.", l.i = [label?, { "#text": "rainbow" }], l.#tran = Chinese glosses.
    /// </summary>
    private static void CollectCeSenses(JsonElement word, List<DictSense> senses, List<string> alts)
    {
        if (!word.TryGetProperty("trs", out var trs) || trs.ValueKind != JsonValueKind.Array) return;
        foreach (var block in trs.EnumerateArray())
        {
            if (!block.TryGetProperty("tr", out var trArr) || trArr.ValueKind != JsonValueKind.Array)
            {
                // Legacy flat shape
                var head = Str(block, "#text") ?? Str(block, "text");
                var tran = Str(block, "#tran") ?? Str(block, "tran");
                if (!string.IsNullOrWhiteSpace(head)) alts.Add(head.Trim());
                if (!string.IsNullOrWhiteSpace(tran))
                    senses.Add(new DictSense { Pos = "", Meaning = CleanHtml(tran.Trim()) });
                continue;
            }

            foreach (var tr in trArr.EnumerateArray())
            {
                if (!tr.TryGetProperty("l", out var l)) continue;
                var pos = (Str(l, "pos") ?? "").Trim();
                var label = "";
                var texts = new List<string>();
                if (l.TryGetProperty("i", out var parts) && parts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.ValueKind == JsonValueKind.String)
                        {
                            var s = part.GetString() ?? "";
                            var m = BracketLabel.Match(s);
                            if (m.Success) label = m.Groups[1].Value.Trim();
                            else if (!string.IsNullOrWhiteSpace(s) && s.Trim() is { Length: > 0 and < 40 } raw
                                     && raw.IndexOfAny(['[', ']']) < 0)
                                texts.Add(raw.Trim().TrimEnd(':', '：'));
                        }
                        else if (part.ValueKind == JsonValueKind.Object)
                        {
                            var tx = Str(part, "#text") ?? Str(part, "text");
                            if (!string.IsNullOrWhiteSpace(tx))
                                texts.Add(tx.Trim());
                        }
                    }
                }

                var gloss = Str(l, "#tran") ?? Str(l, "tran");
                if (!string.IsNullOrWhiteSpace(gloss))
                    gloss = CleanHtml(gloss.Trim());
                if (!string.IsNullOrWhiteSpace(gloss) &&
                    (gloss.Contains("（姓氏）", StringComparison.Ordinal) ||
                     gloss.StartsWith("【名】", StringComparison.Ordinal)))
                    gloss = null;

                var posOut = !string.IsNullOrWhiteSpace(pos) ? pos
                    : !string.IsNullOrWhiteSpace(label) ? label
                    : "";

                if (texts.Count > 0)
                {
                    foreach (var tx in texts) alts.Add(tx);
                    // 有道：英文词头 + 中文多义项（#tran），不是只丢一个 rainbow。
                    var head = string.Join("；", texts);
                    var meaning = string.IsNullOrWhiteSpace(gloss) ? head : head + "；" + gloss;
                    senses.Add(new DictSense { Pos = posOut, Meaning = meaning });
                }
                else if (!string.IsNullOrWhiteSpace(gloss))
                {
                    senses.Add(new DictSense { Pos = posOut, Meaning = gloss });
                }
            }
        }
    }

    private static void CollectNewhh(JsonElement root, ref string? phone, List<DictSense> senses)
    {
        if (!root.TryGetProperty("newhh", out var hh)) return;
        if (!hh.TryGetProperty("dataList", out var list) || list.ValueKind != JsonValueKind.Array) return;
        foreach (var item in list.EnumerateArray())
        {
            phone ??= Str(item, "pinyin");
            if (!item.TryGetProperty("sense", out var senseArr) || senseArr.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var s in senseArr.EnumerateArray())
            {
                var cat = Str(s, "cat") ?? "";
                if (!s.TryGetProperty("def", out var defs) || defs.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var d in defs.EnumerateArray())
                {
                    if (d.ValueKind != JsonValueKind.String) continue;
                    var meaning = d.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(meaning)) continue;
                    senses.Add(new DictSense { Pos = cat, Meaning = meaning });
                }
            }
        }
    }

    private static void CollectWebAlts(JsonElement root, string query, List<string> alts)
    {
        if (!root.TryGetProperty("web_trans", out var web)) return;
        if (!web.TryGetProperty("web-translation", out var list) || list.ValueKind != JsonValueKind.Array)
            return;

        foreach (var item in list.EnumerateArray())
        {
            var key = Str(item, "key");
            var same = false;
            if (item.TryGetProperty("@same", out var sameEl))
            {
                same = sameEl.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.String => string.Equals(sameEl.GetString(), "true", StringComparison.OrdinalIgnoreCase),
                    _ => false,
                };
            }
            // Prefer the entry that matches the query (@same or equal key).
            if (!same &&
                !string.IsNullOrEmpty(key) &&
                !string.Equals(key, query, StringComparison.OrdinalIgnoreCase) &&
                alts.Count > 0)
                continue;

            if (!item.TryGetProperty("trans", out var trans) || trans.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var t in trans.EnumerateArray())
            {
                var v = Str(t, "value");
                if (!string.IsNullOrWhiteSpace(v))
                    alts.Add(v.Trim());
            }

            if (alts.Count > 0) break;
        }
    }

    private static IEnumerable<string> DedupPreserve(IEnumerable<string> items, string exclude)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { exclude.Trim() };
        foreach (var item in items)
        {
            var t = item.Trim();
            if (t.Length == 0 || t.Length > 40) continue;
            if (!seen.Add(t)) continue;
            yield return t;
        }
    }

    private static string CleanHtml(string s)
        => Regex.Replace(s, "<[^>]+>", "").Replace("&nbsp;", " ").Trim();

    private static bool TryWord(JsonElement root, string key, out JsonElement word)
    {
        word = default;
        if (!root.TryGetProperty(key, out var section)) return false;
        if (!section.TryGetProperty("word", out var w)) return false;
        if (w.ValueKind == JsonValueKind.Object)
        {
            word = w;
            return true;
        }

        if (w.ValueKind == JsonValueKind.Array && w.GetArrayLength() > 0)
        {
            word = w[0];
            return true;
        }

        return false;
    }

    private static string? Phrase(JsonElement word)
    {
        if (word.TryGetProperty("return-phrase", out var rp))
        {
            if (rp.ValueKind == JsonValueKind.String) return rp.GetString();
            if (rp.TryGetProperty("l", out var l) && l.TryGetProperty("i", out var i))
            {
                if (i.ValueKind == JsonValueKind.String) return i.GetString();
                if (i.ValueKind == JsonValueKind.Array && i.GetArrayLength() > 0 && i[0].ValueKind == JsonValueKind.String)
                    return i[0].GetString();
            }
        }
        return Str(word, "return-phrase");
    }

    private static string? Str(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
