using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Glance.Core;

public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _baseDir;
    private readonly string _settingsFile;
    private readonly object _gate = new();
    private string? _loadWarning;

    public ConfigStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "com.harukaon.glance"))
    {
    }

    /// <summary>Test / alternate root.</summary>
    public ConfigStore(string baseDir)
    {
        _baseDir = baseDir;
        _settingsFile = Path.Combine(_baseDir, "settings.json");
    }

    public string BaseDir => _baseDir;

    /// <summary>
    /// Warning from the most recent recovery (corrupt file / unreadable fields), shown to the
    /// user once. Sticky until <see cref="ConsumeLoadWarning"/> is called.
    /// </summary>
    public string? LastLoadWarning => Volatile.Read(ref _loadWarning);

    /// <summary>Returns the pending settings-recovery warning (if any) and clears it.</summary>
    public string? ConsumeLoadWarning() => Interlocked.Exchange(ref _loadWarning, null);

    public TranslatorSettings LoadSettings()
    {
        lock (_gate) return LoadUnlocked();
    }

    public void SaveSettings(TranslatorSettings settings)
    {
        lock (_gate) SaveUnlocked(settings);
    }

    /// <summary>Atomic read-modify-write so main/settings/overlay don't clobber each other.</summary>
    public TranslatorSettings Update(Action<TranslatorSettings> mutate)
    {
        lock (_gate)
        {
            var settings = LoadUnlocked();
            mutate(settings);
            SaveUnlocked(settings);
            return settings;
        }
    }

    private TranslatorSettings LoadUnlocked()
    {
        Directory.CreateDirectory(_baseDir);
        if (!File.Exists(_settingsFile))
        {
            var fresh = new TranslatorSettings();
            SaveUnlocked(fresh);
            return CloneWithPlainSecrets(fresh);
        }

        string json;
        try
        {
            json = File.ReadAllText(_settingsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable (locked/permission) — keep in-memory defaults without touching the file.
            Volatile.Write(ref _loadWarning, $"无法读取设置文件（{ex.Message}），本次使用默认设置。");
            return new TranslatorSettings();
        }

        List<string> dropped;
        TranslatorSettings settings;
        try
        {
            settings = ParseSettings(json, out dropped);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            // Corrupt / truncated / not a JSON object — quarantine a copy and start clean.
            var backup = BackupCorrupt();
            var fallback = new TranslatorSettings();
            try { SaveUnlocked(fallback); } catch (IOException) { /* keep using in-memory defaults */ }
            Volatile.Write(ref _loadWarning,
                "设置文件已损坏，已恢复为默认设置" + (backup is null ? "。" : $"（原文件备份：{backup}）。"));
            return CloneWithPlainSecrets(fallback);
        }

        if (dropped.Count > 0)
        {
            // Drop only the unreadable fields (unknown enum values, wrong types) — keep every
            // other setting (hotkeys, proxy, API key) instead of wiping the whole file.
            var backup = BackupCorrupt();
            try
            {
                SaveUnlocked(settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Normalized write failed; keep the in-memory settings and the backup intact.
                _ = backup;
            }
            Volatile.Write(ref _loadWarning,
                $"设置文件中有 {dropped.Count} 项无法识别（{string.Join("、", dropped)}），已恢复为默认值；其他设置已保留"
                + (backup is null ? "。" : $"（原文件备份：{backup}）。"));
        }

        return CloneWithPlainSecrets(settings);
    }

    private string? BackupCorrupt()
    {
        try
        {
            var bak = _settingsFile + ".corrupt-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            File.Copy(_settingsFile, bak, overwrite: true);
            return bak;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Deserialize field by field so one bad value (e.g. a removed enum engine or a wrong
    /// type) doesn't wipe every other setting. Offending fields are reported in <paramref name="dropped"/>.
    /// </summary>
    private static TranslatorSettings ParseSettings(string json, out List<string> dropped)
    {
        dropped = [];
        var node = JsonNode.Parse(json);
        if (node is not JsonObject obj)
            throw new JsonException("settings.json root is not an object");

        var clean = new JsonObject();
        foreach (var (name, value) in obj)
        {
            if (value is null) continue;
            var prop = typeof(TranslatorSettings).GetProperty(
                name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop?.CanWrite != true) continue; // unknown / read-only field → default

            try
            {
                // Validate through the real serializer so enums and nested types must match.
                var validated = JsonSerializer.Deserialize(value, prop.PropertyType, JsonOptions);
                if (validated is not null)
                    clean[prop.Name] = JsonSerializer.SerializeToNode(validated, prop.PropertyType, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                dropped.Add(name);
            }
        }

        var settings = clean.Deserialize<TranslatorSettings>(JsonOptions) ?? new TranslatorSettings();
        return settings;
    }

    private void SaveUnlocked(TranslatorSettings settings)
    {
        Directory.CreateDirectory(_baseDir);
        var toWrite = CloneForDisk(settings);
        var json = JsonSerializer.Serialize(toWrite, JsonOptions);
        var tmp = _settingsFile + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _settingsFile, overwrite: true);
    }

    /// <summary>In-memory settings always hold plaintext API keys.</summary>
    private static TranslatorSettings CloneWithPlainSecrets(TranslatorSettings s)
    {
        s.LlmConfig ??= new LlmConfig();
        s.LlmConfig.ApiKey = SecretStore.Unprotect(s.LlmConfig.ApiKey);
        return s;
    }

    /// <summary>On disk, API keys are DPAPI-wrapped.</summary>
    private static TranslatorSettings CloneForDisk(TranslatorSettings s)
    {
        // Shallow copy the graph we mutate so callers keep plaintext in memory.
        var copy = JsonSerializer.Deserialize<TranslatorSettings>(
                       JsonSerializer.Serialize(s, JsonOptions), JsonOptions)
                   ?? new TranslatorSettings();
        copy.LlmConfig ??= new LlmConfig();
        copy.LlmConfig.ApiKey = SecretStore.Protect(s.LlmConfig?.ApiKey ?? "");
        return copy;
    }
}
