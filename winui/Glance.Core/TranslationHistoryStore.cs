using System.Text.Json;

namespace Glance.Core;

public sealed record TranslationHistoryEntry(string Source, string Target, DateTimeOffset Time);

public sealed class TranslationHistoryStore(string directory)
{
    private readonly object _gate = new();
    private readonly string _file = Path.Combine(directory, "translation-history.json");

    public List<TranslationHistoryEntry> Load()
    {
        lock (_gate) return LoadUnlocked();
    }

    private List<TranslationHistoryEntry> LoadUnlocked()
    {
        if (!File.Exists(_file)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<TranslationHistoryEntry>>(File.ReadAllText(_file)) ?? [];
        }
        catch (Exception ex) { throw new IOException("历史记录读取失败，已保留原文件。", ex); }
    }

    public void Add(string source, string target)
    {
        source = source.Trim();
        target = target.Trim();
        if (source.Length == 0 || target.Length == 0) return;
        lock (_gate)
        {
            var entries = LoadUnlocked();
            entries.RemoveAll(e => e.Source == source && e.Target == target);
            entries.Insert(0, new(source, target, DateTimeOffset.Now));
            if (entries.Count > 200) entries.RemoveRange(200, entries.Count - 200);
            SaveUnlocked(entries);
        }
    }

    public void Clear()
    {
        lock (_gate) SaveUnlocked([]);
    }

    private void SaveUnlocked(List<TranslationHistoryEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries));
        if (File.Exists(_file)) File.Replace(temp, _file, null);
        else File.Move(temp, _file);
    }
}
