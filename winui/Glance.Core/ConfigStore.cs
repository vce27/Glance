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

    public ConfigStore(string? baseDir = null)
    {
        _baseDir = baseDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "com.harukaon.glance");
        _settingsFile = Path.Combine(_baseDir, "settings.json");
    }

    public string BaseDir => _baseDir;

    public void Ensure()
    {
        Directory.CreateDirectory(_baseDir);
        lock (_gate)
        {
            if (!File.Exists(_settingsFile))
                File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new TranslatorSettings(), JsonOptions));
        }
    }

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
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new TranslatorSettings(), JsonOptions));

        var json = File.ReadAllText(_settingsFile);
        try
        {
            return JsonSerializer.Deserialize<TranslatorSettings>(json, JsonOptions) ?? new TranslatorSettings();
        }
        catch (JsonException)
        {
            // Old builds stored removed engines (google/microsoft/…). Coerce to Bing and retry.
            var node = JsonNode.Parse(json);
            if (node is JsonObject obj)
                obj["textTranslateEngine"] = "bing";
            return JsonSerializer.Deserialize<TranslatorSettings>(node?.ToJsonString() ?? "{}", JsonOptions)
                   ?? new TranslatorSettings();
        }
    }

    private void SaveUnlocked(TranslatorSettings settings)
    {
        Directory.CreateDirectory(_baseDir);
        File.WriteAllText(_settingsFile, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
