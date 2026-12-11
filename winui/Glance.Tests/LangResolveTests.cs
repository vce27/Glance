using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>Youdao-style 英汉互译 language pair resolution.</summary>
public class LangResolveTests
{
    [Theory]
    [InlineData("hello world", "en")]
    [InlineData("三个可疑模组都禁用了？", "zh-CHS")]
    [InlineData("OK了吗", "zh-CHS")]
    [InlineData("Hello 世界", "zh-CHS")]
    [InlineData("AutoFish", "en")]
    [InlineData("", "en")]
    [InlineData("好", "zh-CHS")]
    public void DetectPrimaryLang(string text, string expected)
        => Assert.Equal(expected, TextScript.DetectPrimaryLang(text));

    [Fact]
    public void Auto_preferred_zh_english_input_goes_to_zh()
    {
        // 有道: 自动→中文偏好下，英文仍译中文
        var (from, to) = LangResolve.Resolve("auto", "zh-CHS", "Disable all mods");
        Assert.Equal("en", from);
        Assert.Equal("zh-CHS", to);
    }

    [Fact]
    public void Auto_preferred_zh_chinese_input_flips_to_en()
    {
        // 有道 to=auto: 原文中文 → 英文
        var (from, to) = LangResolve.Resolve("auto", "zh-CHS", "三个可疑模组都禁用了？");
        Assert.Equal("zh-CHS", from);
        Assert.Equal("en", to);
    }

    [Fact]
    public void Auto_preferred_en_english_input_flips_to_zh()
    {
        var (from, to) = LangResolve.Resolve("auto", "en", "hello world");
        Assert.Equal("en", from);
        Assert.Equal("zh-CHS", to);
    }

    [Fact]
    public void Auto_preferred_en_chinese_input_goes_to_en()
    {
        var (from, to) = LangResolve.Resolve("auto", "en", "你好世界");
        Assert.Equal("zh-CHS", from);
        Assert.Equal("en", to);
    }

    [Fact]
    public void Explicit_from_is_unchanged()
    {
        var (from, to) = LangResolve.Resolve("ja", "zh-CHS", "こんにちは");
        Assert.Equal("ja", from);
        Assert.Equal("zh-CHS", to);
    }

    [Fact]
    public void Auto_to_japanese_does_not_force_en_zh_flip()
    {
        var (from, to) = LangResolve.Resolve("auto", "ja", "三个模组");
        Assert.Equal("auto", from);
        Assert.Equal("ja", to);
    }

    [Fact]
    public void Image_auto_zh_or_en_uses_server_auto_pair()
    {
        // 有道智云: from=auto&to=auto → 默认中文，原文中文则英文
        Assert.Equal(("auto", "auto"), LangResolve.ResolveForImage("auto", "zh-CHS"));
        Assert.Equal(("auto", "auto"), LangResolve.ResolveForImage("auto", "en"));
        Assert.Equal(("auto", "ja"), LangResolve.ResolveForImage("auto", "ja"));
        Assert.Equal(("zh-CHS", "en"), LangResolve.ResolveForImage("zh-CHS", "en"));
    }

    [Fact]
    public void TranslateText_path_must_call_LangResolve()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("AppServices.cs"),
            "public Task<TextTranslationResult> TranslateTextAsync");
        Assert.Contains("LangResolve.Resolve", body, StringComparison.Ordinal);
    }
}
