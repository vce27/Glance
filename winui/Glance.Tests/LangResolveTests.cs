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

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("hello", 0)]
    [InlineData("好", 1)]
    [InlineData("内存管理", 4)]
    [InlineData("轻量级实时内存管理应用程序，用于监控和清理计算机上的系统内存。", 29)]
    public void CountCjk(string? text, int expected)
        => Assert.Equal(expected, TextScript.CountCjk(text));

    [Fact]
    public void MainPage_side_pinyin_hides_after_eight_han_chars()
    {
        var src = TestSource.Fixture("MainPage.xaml.cs");
        Assert.Contains("MaxSidePinyinHanChars = 8", src, StringComparison.Ordinal);
        Assert.Contains("ShouldShowSidePinyin", src, StringComparison.Ordinal);
        Assert.Contains("CountCjk", src, StringComparison.Ordinal);
    }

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
            "public async Task<TextTranslationResult> TranslateTextAsync");
        Assert.Contains("LangResolve.Resolve", body, StringComparison.Ordinal);
    }
}
