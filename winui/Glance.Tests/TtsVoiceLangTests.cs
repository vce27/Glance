using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class TtsVoiceLangTests
{
    [Theory]
    [InlineData("auto", "hello", "en")]
    [InlineData("auto", "你好", "zh-CHS")]
    [InlineData("", "hello", "en")]
    [InlineData(null, "你好", "zh-CHS")]
    [InlineData("ja", "hello", "ja")]
    public void ResolveKey_auto_or_explicit(string? ui, string text, string expected)
        => Assert.Equal(expected, TtsVoiceLang.ResolveKey(ui, text, preferContent: false));

    // ④ content vs UI mismatch (英汉互译后译文框)
    [Fact]
    public void ResolveKey_prefers_content_when_ui_zh_but_text_en()
        => Assert.Equal("en", TtsVoiceLang.ResolveKey("zh-CHS", "Have all three modules", preferContent: true));

    [Fact]
    public void ResolveKey_prefers_content_when_ui_en_but_text_zh()
        => Assert.Equal("zh-CHS", TtsVoiceLang.ResolveKey("en", "三个模组", preferContent: true));

    [Fact]
    public void ResolveKey_can_disable_content_prefer()
        => Assert.Equal("zh-CHS", TtsVoiceLang.ResolveKey("zh-CHS", "hello", preferContent: false));

    // ⑥ empty text
    [Fact]
    public void ResolveKey_empty_text_defaults_en_when_auto()
        => Assert.Equal("en", TtsVoiceLang.ResolveKey("auto", "   "));

    // ⑥ empty text must NOT flip UI ZH→EN (LooksChinese("") == false trap)
    [Fact]
    public void ResolveKey_empty_text_keeps_ui_zh_when_preferContent()
        => Assert.Equal("zh-CHS", TtsVoiceLang.ResolveKey("zh-CHS", "  ", preferContent: true));

    [Fact]
    public void ResolveKey_null_text_keeps_ui_en_when_preferContent()
        => Assert.Equal("en", TtsVoiceLang.ResolveKey("en", null, preferContent: true));

    [Theory]
    [InlineData("zh-CHS", "zh-CN")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("en", "en-US")]
    [InlineData("ja", "ja-JP")]
    [InlineData("unknown", "zh-CN")]
    [InlineData(null, "zh-CN")]
    [InlineData("", "zh-CN")]
    [InlineData("ZH-CHS", "zh-CN")] // case-insensitive map
    public void ToSpeechLocale(string? key, string locale)
        => Assert.Equal(locale, TtsVoiceLang.ToSpeechLocale(key));

    [Fact]
    public void ResolveLocale_composes_key_and_map()
    {
        Assert.Equal("en-US", TtsVoiceLang.ResolveLocale("zh-CHS", "Have all three modules"));
        Assert.Equal("zh-CN", TtsVoiceLang.ResolveLocale("en", "三个模组"));
        Assert.Equal("en-US", TtsVoiceLang.ResolveLocale("auto", "hello"));
    }

    // ⑦ repeat stable
    [Fact]
    public void ResolveKey_idempotent()
    {
        var a = TtsVoiceLang.ResolveKey("auto", "Disable all mods");
        var b = TtsVoiceLang.ResolveKey("auto", "Disable all mods");
        Assert.Equal(a, b);
        Assert.Equal("en", a);
    }
}
