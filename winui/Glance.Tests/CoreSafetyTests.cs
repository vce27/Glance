using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class CoreSafetyTests
{
    [Fact]
    public void Corrupt_wordbook_is_preserved_on_write()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-wb-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "wordbook.json");
            File.WriteAllText(file, "{ incomplete");
            var store = new WordbookStore(dir);
            Assert.Throws<IOException>(() => store.Upsert("word", "译文"));
            Assert.Equal("{ incomplete", File.ReadAllText(file));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("Ctrl+Shift+X", true)]
    [InlineData("F4", true)]
    [InlineData("Ctrl+", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void HotkeyParser_TryParse(string? raw, bool ok)
    {
        Assert.Equal(ok, HotkeyParser.TryParse(raw, out _));
    }

    [Fact]
    public void HotkeyParser_Canonicalize_normalizes_case()
    {
        Assert.Equal("Ctrl+Shift+X", HotkeyParser.Canonicalize("ctrl+shift+x"));
        Assert.Equal("F4", HotkeyParser.Canonicalize("f4"));
    }

    [Fact]
    public void Youdao_upload_sign_is_stable()
    {
        var bytes = "glance-sign-fixture"u8.ToArray();
        var a = YoudaoClient.BuildUploadSign("deskdict", bytes, "0.123");
        var b = YoudaoClient.BuildUploadSign("deskdict", bytes, "0.123");
        Assert.Equal(a, b);
        Assert.Equal(32, a.Length);
    }

    [Fact]
    public void Youdao_image_translate_must_not_save_cloud_history()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "YoudaoClient.cs");
        if (!File.Exists(path))
        {
            // Fixture optional — assert via source next to Core if present.
            path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Glance.Core", "YoudaoClient.cs"));
        }
        Assert.True(File.Exists(path), "YoudaoClient.cs not found for history-flag contract");
        var src = File.ReadAllText(path);
        Assert.Contains("\"false\"), \"isSaveHistory\"", src, StringComparison.Ordinal);
        Assert.Contains("\"false\"), \"isSyncSaveHistory\"", src, StringComparison.Ordinal);
        Assert.DoesNotContain("\"true\"), \"isSaveHistory\"", src, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigStore_survives_corrupt_file_and_roundtrips_settings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-config-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ not json");
            var store = new ConfigStore(dir);
            var loaded = store.LoadSettings();
            Assert.NotNull(loaded);
            Assert.Equal("auto", loaded.FromLang);
            // Corrupt file is backed up and the user is told instead of silently losing settings.
            Assert.Single(Directory.GetFiles(dir, "settings.json.corrupt-*"));
            var warning = store.ConsumeLoadWarning();
            Assert.NotNull(warning);
            Assert.Contains("损坏", warning);
            Assert.Null(store.LastLoadWarning);

            loaded.Hotkey = "Ctrl+Alt+G";
            loaded.LlmConfig.ApiKey = "sk-test-key";
            store.SaveSettings(loaded);

            var disk = File.ReadAllText(Path.Combine(dir, "settings.json"));
            Assert.Contains("dpapi:", disk, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-test-key", disk, StringComparison.Ordinal);

            var again = store.LoadSettings();
            Assert.Equal("Ctrl+Alt+G", again.Hotkey);
            Assert.Equal("sk-test-key", again.LlmConfig.ApiKey);
            Assert.Null(store.LastLoadWarning);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ConfigStore_drops_only_invalid_fields_and_keeps_the_rest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-config-salvage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"), """
            {
              "hotkey": "Ctrl+Alt+K",
              "copyHotkey": "Ctrl+Alt+L",
              "proxyMode": "bogus-mode",
              "textTranslateEngine": "google",
              "customProxy": "http://127.0.0.1:7890",
              "autoCheckUpdates": false,
              "llmConfig": { "baseUrl": "https://example.test/v1", "apiKey": "dpapi:ignored", "model": "m1" }
            }
            """);
            var store = new ConfigStore(dir);
            var loaded = store.LoadSettings();

            // Valid fields survive; only the unreadable ones fall back to defaults.
            Assert.Equal("Ctrl+Alt+K", loaded.Hotkey);
            Assert.Equal("Ctrl+Alt+L", loaded.CopyHotkey);
            Assert.Equal("http://127.0.0.1:7890", loaded.CustomProxy);
            Assert.False(loaded.AutoCheckUpdates);
            Assert.Equal("https://example.test/v1", loaded.LlmConfig.BaseUrl);
            Assert.Equal("m1", loaded.LlmConfig.Model);
            Assert.Equal(ProxyMode.System, loaded.ProxyMode);
            Assert.Equal(TextTranslateEngine.Bing, loaded.TextTranslateEngine);

            var warning = store.ConsumeLoadWarning();
            Assert.NotNull(warning);
            Assert.Contains("proxyMode", warning);
            Assert.Contains("textTranslateEngine", warning);
            Assert.Single(Directory.GetFiles(dir, "settings.json.corrupt-*"));

            // Cleaned file was rewritten, so the next load is warning-free and keeps the data.
            var again = store.LoadSettings();
            Assert.Equal("Ctrl+Alt+K", again.Hotkey);
            Assert.Equal(ProxyMode.System, again.ProxyMode);
            Assert.Null(store.LastLoadWarning);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ConfigStore_roundtrips_toolbar_opacity_and_drops_invalid_value()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-config-opacity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ConfigStore(dir);
            var settings = store.LoadSettings();
            Assert.Equal(OverlayToolbarOpacity.Opaque, settings.ToolbarOpacity);

            settings.ToolbarOpacity = OverlayToolbarOpacity.Translucent;
            store.SaveSettings(settings);
            Assert.Equal(OverlayToolbarOpacity.Translucent, store.LoadSettings().ToolbarOpacity);
            Assert.Contains("\"toolbarOpacity\": \"translucent\"",
                File.ReadAllText(Path.Combine(dir, "settings.json")), StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(dir, "settings.json"), """
            {
              "hotkey": "Ctrl+Alt+K",
              "toolbarOpacity": "glass"
            }
            """);
            var recovered = store.LoadSettings();
            Assert.Equal("Ctrl+Alt+K", recovered.Hotkey);
            Assert.Equal(OverlayToolbarOpacity.Opaque, recovered.ToolbarOpacity);
            var warning = store.ConsumeLoadWarning();
            Assert.NotNull(warning);
            Assert.Contains("toolbarOpacity", warning);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SecretStore_roundtrip()
    {
        var wrapped = SecretStore.Protect("hello-secret");
        Assert.StartsWith("dpapi:", wrapped, StringComparison.Ordinal);
        Assert.Equal("hello-secret", SecretStore.Unprotect(wrapped));
        Assert.Equal("legacy-plain", SecretStore.Unprotect("legacy-plain"));
    }

    [Theory]
    [InlineData(false, new string[0], false)]
    [InlineData(true, new string[0], true)]
    [InlineData(false, new[] { "--show" }, false)]
    [InlineData(true, new[] { "--show" }, false)]
    [InlineData(false, new[] { "--minimized" }, true)]
    [InlineData(true, new[] { "--minimized", "--show" }, false)]
    public void LaunchArgs_start_minimized(bool startInTray, string[] args, bool expect)
        => Assert.Equal(expect, LaunchArgs.ShouldStartMinimized(args, startInTray));

    [Fact]
    public void WordbookStore_upsert_remove_is_consistent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-wb-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WordbookStore(dir);
            store.Upsert("hello", "你好", "həˈloʊ");
            Assert.True(store.Contains("Hello"));
            Assert.True(store.RemoveByWord("HELLO"));
            Assert.False(store.Contains("hello"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Update_check_must_not_auto_download()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("AppUpdateService.cs"),
            "public async Task<UpdateCheckOutcome> CheckAsync");
        Assert.DoesNotContain("StartBackgroundDownload", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_uses_multi_thread_range_downloader()
    {
        var src = TestSource.Fixture("AppUpdateService.cs");
        Assert.Contains("MultiThreadFileDownloader", src, StringComparison.Ordinal);
        Assert.Contains("SimpleWebSource", src, StringComparison.Ordinal);
        Assert.Contains("LatestDownloadBaseUrl", src, StringComparison.Ordinal);

        var dlPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MultiThreadFileDownloader.cs");
        if (!File.Exists(dlPath))
            dlPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "Glance.App", "MultiThreadFileDownloader.cs"));
        Assert.True(File.Exists(dlPath), dlPath);
        var dl = File.ReadAllText(dlPath);
        Assert.Contains("RangeHeaderValue", dl, StringComparison.Ordinal);
        Assert.Contains("TryDownloadParallelAsync", dl, StringComparison.Ordinal);
        Assert.Contains("TryDownloadResumableAsync", dl, StringComparison.Ordinal);
        Assert.Contains("RaceRankUrlsAsync", dl, StringComparison.Ordinal);
        Assert.Contains("GitHubDownloadUrls.Candidates", dl, StringComparison.Ordinal);
        Assert.Contains("base.DownloadFile", dl, StringComparison.Ordinal);
    }
}
