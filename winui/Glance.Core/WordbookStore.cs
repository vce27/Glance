using System.Text.Json;

namespace Glance.Core;

public sealed class WordbookEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Word { get; set; } = "";
    public string Translation { get; set; } = "";
    /// <summary>IPA / pinyin display, e.g. "美 /həˈloʊ/  英 /həˈləʊ/" or "nǐ hǎo".</summary>
    public string Phonetic { get; set; } = "";
    public long AddedAtUnix { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

/// <summary>Local JSON wordbook under the same AppData folder as settings.</summary>
public sealed class WordbookStore
{
    private readonly string _file;
    private readonly object _gate = new();

    public WordbookStore(string baseDir)
    {
        Directory.CreateDirectory(baseDir);
        _file = Path.Combine(baseDir, "wordbook.json");
    }

    public List<WordbookEntry> Load()
    {
        lock (_gate) return LoadUnlocked();
    }

    public void Save(IEnumerable<WordbookEntry> entries)
    {
        lock (_gate) SaveUnlocked(entries.ToList());
    }

    public bool Contains(string word)
    {
        word = word.Trim();
        if (string.IsNullOrEmpty(word)) return false;
        lock (_gate)
        {
            try { return LoadUnlocked().Any(e => string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase)); }
            catch (IOException) { return false; }
        }
    }

    public bool RemoveByWord(string word)
    {
        word = word.Trim();
        if (string.IsNullOrEmpty(word)) return false;
        lock (_gate)
        {
            var list = LoadUnlocked();
            var n = list.RemoveAll(e => string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase));
            if (n == 0) return false;
            SaveUnlocked(list);
            return true;
        }
    }

    /// <summary>Add or refresh translation for the same word (case-insensitive).</summary>
    public WordbookEntry Upsert(string word, string translation, string? phonetic = null)
    {
        word = word.Trim();
        translation = translation.Trim();
        phonetic = phonetic?.Trim() ?? "";
        if (string.IsNullOrEmpty(word))
            throw new ArgumentException("empty word");

        lock (_gate)
        {
            var list = LoadUnlocked();
            var existing = list.FirstOrDefault(e =>
                string.Equals(e.Word, word, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (!string.IsNullOrEmpty(translation))
                    existing.Translation = translation;
                if (!string.IsNullOrEmpty(phonetic))
                    existing.Phonetic = phonetic;
                existing.AddedAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                list.Remove(existing);
                list.Insert(0, existing);
                SaveUnlocked(list);
                return existing;
            }

            var entry = new WordbookEntry { Word = word, Translation = translation, Phonetic = phonetic };
            list.Insert(0, entry);
            SaveUnlocked(list);
            return entry;
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var list = LoadUnlocked();
            var n = list.RemoveAll(e => e.Id == id);
            if (n == 0) return false;
            SaveUnlocked(list);
            return true;
        }
    }

    private List<WordbookEntry> LoadUnlocked()
    {
        if (!File.Exists(_file)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<WordbookEntry>>(File.ReadAllText(_file), ConfigStore.JsonOptions)
                   ?? [];
        }
        catch (Exception ex)
        {
            throw new IOException("生词本读取失败，已停止写入以保留原有数据。", ex);
        }
    }

    private void SaveUnlocked(List<WordbookEntry> entries)
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries, ConfigStore.JsonOptions));
        File.Move(tmp, _file, overwrite: true);
    }
}
