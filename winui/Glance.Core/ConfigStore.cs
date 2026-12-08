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

        var json = File.ReadAllText(_settingsFile);
        try
        {
            return ParseSettings(json);
        }
        catch (Exception)
        {
            // Corrupt / truncated / unreadable — quarantine and start clean.
            try
            {
                var bak = _settingsFile + ".corrupt-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                File.Copy(_settingsFile, bak, overwrite: true);
            }
            catch { /* ignore */ }
            var fallback = new TranslatorSettings();
            SaveUnlocked(fallback);
            return CloneWithPlainSecrets(fallback);
        }
    }

    private TranslatorSettings ParseSettings(string json)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<TranslatorSettings>(json, JsonOptions)
                           ?? new TranslatorSettings();
            return CloneWithPlainSecrets(settings);
        }
        catch (JsonException)
        {
            // Old builds stored removed engines (google/microsoft/offline/…). Coerce to Bing and retry.
            var node = JsonNode.Parse(json)
                       ?? throw new JsonException("settings.json is not JSON");
            if (node is JsonObject obj)
                obj["textTranslateEngine"] = "bing";
            var settings = JsonSerializer.Deserialize<TranslatorSettings>(node.ToJsonString(), JsonOptions)
                           ?? new TranslatorSettings();
            return CloneWithPlainSecrets(settings);
        }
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
        copy.LlmConfig.ApiKey = SecretStore.Protect(s.LlmConfig.ApiKey);
        return copy;
    }
}
