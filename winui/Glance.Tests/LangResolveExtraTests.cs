using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>Boundary / empty / regression extras for 英汉互译 + multi-entry wiring.</summary>
public class LangResolveExtraTests
{
    // ⑥ empty / null inputs
    [Theory]
    [InlineData(null, null, "hi", "en", "zh-CHS")]
    [InlineData("", "", "hi", "en", "zh-CHS")]
    [InlineData("  ", "auto", "hi", "en", "zh-CHS")]
    [InlineData("auto", null, "你好", "zh-CHS", "en")]
    public void Resolve_null_whitespace(string? from, string? to, string text, string expFrom, string expTo)
    {
        var (f, t) = LangResolve.Resolve(from, to, text);
        Assert.Equal(expFrom, f);
        Assert.Equal(expTo, t);
    }

    [Fact]
    public void Resolve_empty_text_with_auto_pref_zh_still_en_to_zh()
    {
        // DetectPrimaryLang("") → en → keep preferred zh
        var (from, to) = LangResolve.Resolve("auto", "zh-CHS", "");
        Assert.Equal("en", from);
        Assert.Equal("zh-CHS", to);
    }

    // ④ zh family aliases
    [Theory]
    [InlineData("zh")]
    [InlineData("zh-CN")]
    [InlineData("zh-Hans")]
    [InlineData("zh-CHT")]
    public void IsZhFamily_aliases(string code)
        => Assert.True(LangResolve.IsZhFamily(code));

    [Theory]
    [InlineData("en")]
    [InlineData("en-US")]
    [InlineData("en-GB")]
    public void IsEn_aliases(string code)
        => Assert.True(LangResolve.IsEn(code));

    // ⑦ repeat resolve stable
    [Fact]
    public void Resolve_idempotent_for_same_input()
    {
        var a = LangResolve.Resolve("auto", "zh-CHS", "三个模组");
        var b = LangResolve.Resolve("auto", "zh-CHS", "三个模组");
        Assert.Equal(a, b);
    }

    // ⑧ multi-entry: text + image + OCR paths all call LangResolve
    [Fact]
    public void MultiEntry_TranslateText_and_image_paths_use_LangResolve()
    {
        var app = TestSource.Fixture("AppServices.cs");
        Assert.Contains("LangResolve.Resolve(", app, StringComparison.Ordinal);
        Assert.Contains("LangResolve.ResolveForImage(", app, StringComparison.Ordinal);

        var capture = TestSource.Fixture("CaptureService.cs");
        Assert.Contains("LangResolve.ResolveForImage(", capture, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiEntry_tts_call_sites_use_shared_TtsPlayer()
    {
        foreach (var file in new[] { "MainPage.xaml.cs", "WordCaptureWindow.xaml.cs", "WordbookWindow.xaml.cs" })
        {
            var src = TestSource.Fixture(file);
            Assert.Contains("TtsPlayer", src, StringComparison.Ordinal);
            Assert.Contains("TtsVoiceLang.ResolveLocale", src, StringComparison.Ordinal);
            // no direct CreateFromUri bypass (silent 500)
            Assert.DoesNotContain("MediaSource.CreateFromUri(YoudaoVoice", src, StringComparison.Ordinal);
        }

        var player = TestSource.Fixture("TtsPlayer.cs");
        Assert.Contains("YoudaoVoice.TryDownloadAsync", player, StringComparison.Ordinal);
        Assert.Contains("SynthesizeTextToStreamAsync", player, StringComparison.Ordinal);
        // SAPI stream must be tracked for Dispose (no leak on Stop/supersede)
        Assert.Contains("_stream = stream", player, StringComparison.Ordinal);
        Assert.Contains("volatile bool _disposed", player, StringComparison.Ordinal);
    }

    // ⑤ exception: Resolve never throws on garbage
    [Theory]
    [InlineData("!!!")]
    [InlineData("12345")]
    [InlineData("\n\t")]
    public void Resolve_non_letter_text_does_not_throw(string text)
    {
        var (from, to) = LangResolve.Resolve("auto", "zh-CHS", text);
        Assert.Equal("en", from);
        Assert.Equal("zh-CHS", to);
    }

    // ④ case-insensitive lang codes (settings / JSON drift)
    [Theory]
    [InlineData("ZH-CHS")]
    [InlineData("Zh-Cn")]
    [InlineData(" ZH ")]
    public void IsZhFamily_case_insensitive(string code)
        => Assert.True(LangResolve.IsZhFamily(code));

    [Theory]
    [InlineData("EN")]
    [InlineData("en-us")]
    [InlineData(" En-GB ")]
    public void IsEn_case_insensitive(string code)
        => Assert.True(LangResolve.IsEn(code));

    [Fact]
    public void Resolve_case_insensitive_preferred_target()
    {
        var (from, to) = LangResolve.Resolve("auto", "ZH-CHS", "hello");
        Assert.Equal("en", from);
        Assert.Equal("zh-CHS", to);
    }

    [Theory]
    [InlineData("ZH-CHS", "zh-CHS")]
    [InlineData("zh-cn", "zh-CHS")]
    [InlineData("zh-Hans", "zh-CHS")]
    [InlineData("EN-US", "en")]
    [InlineData("AUTO", "auto")]
    [InlineData("ja", "ja")]
    public void Canonical_normalizes_known_codes(string raw, string expected)
        => Assert.Equal(expected, LangResolve.Canonical(raw));

    [Fact]
    public void Resolve_explicit_mixed_case_is_canonical_for_apis()
    {
        var (from, to) = LangResolve.Resolve("ZH-CN", "EN-US", "hello");
        Assert.Equal("zh-CHS", from);
        Assert.Equal("en", to);
    }

    // ⑥ ResolveForImage empty / null
    [Theory]
    [InlineData(null, null, "auto", "auto")]
    [InlineData("", "", "auto", "auto")]
    [InlineData("auto", "auto", "auto", "auto")]
    [InlineData("  ", "EN", "auto", "auto")]
    public void ResolveForImage_empty_and_en_zh(string? from, string? to, string expFrom, string expTo)
        => Assert.Equal((expFrom, expTo), LangResolve.ResolveForImage(from, to));

    // ⑧ MainPage swap keeps auto (Youdao-style) — source contract
    [Fact]
    public void MultiEntry_MainPage_swap_keeps_auto_source()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("MainPage.xaml.cs"),
            "private void OnSwapLang");
        Assert.Contains("SelectLang(FromLangBox, \"auto\")", body, StringComparison.Ordinal);
        Assert.Contains("LangResolve.IsZhFamily", body, StringComparison.Ordinal);
        Assert.Contains("LangResolve.IsEn", body, StringComparison.Ordinal);
    }

    // ② live Bing + LangResolve integration
    [SkippableFact]
    public async Task Live_Bing_auto_pair_en_and_zh()
    {
        TranslatorSettings settings;
        try { settings = new ConfigStore().LoadSettings(); }
        catch (Exception ex) { throw new SkipException("no settings: " + ex.Message); }

        var bing = new BingTranslateClient();
        async Task<(string from, string to, string outText)> Go(string text)
        {
            var (from, to) = LangResolve.Resolve(settings.FromLang, settings.ToLang, text);
            try
            {
                var r = await bing.TranslateAsync(text, from, to, settings);
                return (from, to, r.TranslatedText);
            }
            catch (Exception ex) { throw new SkipException("bing: " + ex.Message); }
        }

        var en = await Go("Disable all mods");
        Assert.Equal("en", en.from);
        Assert.Equal("zh-CHS", en.to);
        Assert.False(string.IsNullOrWhiteSpace(en.outText));
        Assert.True(TextScript.LooksChinese(en.outText));

        var zh = await Go("三个可疑模组都禁用了？");
        Assert.Equal("zh-CHS", zh.from);
        Assert.Equal("en", zh.to);
        Assert.False(string.IsNullOrWhiteSpace(zh.outText));
        Assert.False(TextScript.LooksChinese(zh.outText));
    }
}
