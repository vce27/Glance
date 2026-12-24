using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class TranslationFeaturesTests
{
    [Fact]
    public void Cache_keys_include_input_and_settings_and_eviction_is_bounded()
    {
        var settings = new TranslatorSettings();
        var key = TranslationCache<string>.Key("image", [1, 2], settings);
        Assert.NotEqual(key, TranslationCache<string>.Key("image", [1, 3], settings));
        settings.ToLang = "en";
        Assert.NotEqual(key, TranslationCache<string>.Key("image", [1, 2], settings));
        var cache = new TranslationCache<string>(2);
        cache.Put("a", "one");
        cache.Put("b", "two");
        cache.Put("c", "three");
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out var value));
        Assert.Equal("two", value);
    }

    [Fact]
    public void Expired_cache_entries_are_not_returned()
    {
        var cache = new TranslationCache<string>(2, TimeSpan.Zero);
        cache.Put("a", "one");
        Assert.False(cache.TryGet("a", out _));
    }

    [Fact]
    public void History_deduplicates_limits_and_clears()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-history-test-" + Guid.NewGuid());
        try
        {
            var store = new TranslationHistoryStore(dir);
            store.Add("", "ignored");
            for (var i = 0; i < 205; i++) store.Add("source" + i, "target" + i);
            store.Add("source204", "target204");
            var entries = new TranslationHistoryStore(dir).Load();
            Assert.Equal(200, entries.Count);
            Assert.Equal("source204", entries[0].Source);
            Assert.Single(entries, e => e.Source == "source204");
            store.Clear();
            Assert.Empty(store.Load());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void History_preserves_unreadable_data_on_add()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-history-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "translation-history.json");
            File.WriteAllText(file, "{broken");
            var store = new TranslationHistoryStore(dir);
            Assert.Throws<IOException>(() => store.Add("a", "b"));
            Assert.Equal("{broken", File.ReadAllText(file));
        }
        finally { Directory.Delete(dir, true); }
    }
}
