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

    public bool Remove(TranslationHistoryEntry entry)
    {
        lock (_gate)
        {
            var entries = LoadUnlocked();
            if (!entries.Remove(entry)) return false;
            SaveUnlocked(entries);
            return true;
        }
    }

    private void SaveUnlocked(List<TranslationHistoryEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(entries));
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temp, _file, overwrite: true); break; }
                catch (Exception ex) when (attempt < 5 && (ex is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(20 << attempt);
                }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
