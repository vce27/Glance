using Glance.Capture;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// ① Unit ④ Boundary ⑤ Exception ⑥ Empty ⑦ Repeat ⑧ Multi-entry for OCR→text polish.
/// </summary>
public class CaptureTranslationPolishTests
{
    // ── PreferPerRegion ──────────────────────────────────────

    [Fact]
    public void ShouldPolishRegion_only_polishes_sentence_like_regions()
    {
        // Icon misread as "L" and returned unchanged — must never go to MT.
        Assert.False(CaptureTranslationPolish.ShouldPolishRegion(new TranslationPair { Source = "L", Target = "L" }));
        // Short title/labels keep Youdao's wording (Bing turned Hermes into 爱马仕).
        Assert.False(CaptureTranslationPolish.ShouldPolishRegion(
            new TranslationPair { Source = "Hermes couldn't start", Target = "赫尔墨斯无法启动" }));
        Assert.False(CaptureTranslationPolish.ShouldPolishRegion(new TranslationPair { Source = "Retry", Target = "重试" }));
        // Long paragraphs still polish.
        Assert.True(CaptureTranslationPolish.ShouldPolishRegion(new TranslationPair
        {
            Source = "Hermes' background service didn't come up. Try one of the recovery steps below.",
            Target = "赫尔墨斯的后台服务未启动。请尝试以下其中一个恢复步骤。",
        }));
        // Missing target must be filled even for short text.
        Assert.True(CaptureTranslationPolish.ShouldPolishRegion(new TranslationPair { Source = "Go", Target = "" }));
    }

    [Fact]
    public void ShouldSkipPolish_short_ui_with_youdao_target()
    {
        Assert.True(CaptureTranslationPolish.ShouldSkipPolish(
        [
            new TranslationPair { Source = "Sidebar design inconsistency", Target = "侧边栏设计不一致" },
        ]));
    }

    [Fact]
    public void ShouldSkipPolish_readme_tagline_skips_for_speed()
    {
        // Craft Anything 一类一行文案：有道已够用，不再干等 Bing。
        Assert.True(CaptureTranslationPolish.ShouldSkipPolish(
        [
            new TranslationPair
            {
                Source = "Craft Anything: understand how any software works, and craft your own.",
                Target = "打造一切：理解任何软件的工作原理，并打造你自己的。",
            },
        ]));
    }

    [Fact]
    public void ShouldSkipPolish_long_sentence_still_polishes()
    {
        var longSrc = new string('a', CaptureTranslationPolish.SkipPolishMaxSourceChars + 20);
        Assert.False(CaptureTranslationPolish.ShouldSkipPolish(
        [
            new TranslationPair { Source = longSrc, Target = "旧译" },
        ]));
    }

    [Fact]
    public void ShouldSkipPolish_missing_target_must_polish()
    {
        Assert.False(CaptureTranslationPolish.ShouldSkipPolish(
        [
            new TranslationPair { Source = "Hello", Target = "" },
        ]));
    }

    [Fact]
    public void PreferPerRegion_two_boxed_sources()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "Hello", Bounds = new TranslationBounds { X = 0, Y = 0, Width = 40, Height = 12 } },
            new() { Source = "World", Bounds = new TranslationBounds { X = 0, Y = 20, Width = 40, Height = 12 } },
        };
        Assert.True(CaptureTranslationPolish.PreferPerRegion(pairs));
    }

    [Fact]
    public void PreferPerRegion_single_line_is_false()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "Create anything with Claude", Target = "x" },
        };
        Assert.False(CaptureTranslationPolish.PreferPerRegion(pairs));
    }

    [Fact]
    public void PreferPerRegion_one_boxed_plus_unboxed_is_false()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "Hello", Bounds = new TranslationBounds { X = 0, Y = 0, Width = 10, Height = 10 } },
            new() { Source = "World" },
        };
        Assert.False(CaptureTranslationPolish.PreferPerRegion(pairs));
    }

    [Fact]
    public void PreferPerRegion_boxed_empty_source_ignored()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "   ", Bounds = new TranslationBounds { X = 0, Y = 0, Width = 10, Height = 10 } },
            new() { Source = "", Bounds = new TranslationBounds { X = 0, Y = 20, Width = 10, Height = 10 } },
            new() { Source = "Only", Bounds = new TranslationBounds { X = 0, Y = 40, Width = 10, Height = 10 } },
        };
        Assert.False(CaptureTranslationPolish.PreferPerRegion(pairs));
    }

    [Fact]
    public void PreferPerRegion_empty_list_is_false()
        => Assert.False(CaptureTranslationPolish.PreferPerRegion([]));

    // ── JoinOcrSources ───────────────────────────────────────

    [Fact]
    public void JoinOcrSources_english_uses_spaces()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "Create anything" },
            new() { Source = "with Claude" },
        };
        Assert.Equal("Create anything with Claude", CaptureTranslationPolish.JoinOcrSources(pairs));
    }

    [Fact]
    public void JoinOcrSources_list_markers_use_newlines()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "System monitor" },
            new() { Source = "• New memory option" },
            new() { Source = "• Cores per row" },
        };
        Assert.Equal(
            "System monitor\n• New memory option\n• Cores per row",
            CaptureTranslationPolish.JoinOcrSources(pairs));
    }

    [Fact]
    public void JoinOcrSources_cjk_no_space()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "你好" },
            new() { Source = "世界" },
        };
        Assert.Equal("你好世界", CaptureTranslationPolish.JoinOcrSources(pairs));
    }

    [Fact]
    public void JoinOcrSources_mixed_cjk_latin()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "用" },
            new() { Source = "Claude" },
            new() { Source = "创造" },
        };
        Assert.Equal("用 Claude 创造", CaptureTranslationPolish.JoinOcrSources(pairs));
    }

    [Fact]
    public void JoinOcrSources_skips_blank_and_trims()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "  Hello  " },
            new() { Source = "   " },
            new() { Source = null! },
            new() { Source = "World" },
        };
        Assert.Equal("Hello World", CaptureTranslationPolish.JoinOcrSources(pairs));
    }

    [Fact]
    public void JoinOcrSources_empty_pairs_returns_empty()
        => Assert.Equal("", CaptureTranslationPolish.JoinOcrSources([]));

    [Fact]
    public void JoinOcrSources_single_returns_as_is()
        => Assert.Equal("Only one", CaptureTranslationPolish.JoinOcrSources(
            [new TranslationPair { Source = "Only one" }]));

    // ── ApplySingleTarget ────────────────────────────────────

    [Fact]
    public void ApplySingleTarget_keeps_image_and_replaces_pairs()
    {
        var response = new TranslationResponse
        {
            RenderedImageBase64 = "abc",
            Pairs =
            [
                new TranslationPair { Source = "a", Target = "旧译", Bounds = new TranslationBounds { X = 1 } },
                new TranslationPair { Source = "b", Target = "旧译2" },
            ],
        };

        var next = CaptureTranslationPolish.ApplySingleTarget(response, "a b", "用 Claude 创造一切");
        Assert.Equal("abc", next.RenderedImageBase64);
        Assert.Single(next.Pairs);
        Assert.Equal("a b", next.Pairs[0].Source);
        Assert.Equal("用 Claude 创造一切", next.Pairs[0].Target);
        Assert.Null(next.Pairs[0].Bounds);
    }

    [Fact]
    public void ApplySingleTarget_uses_union_of_complete_bounds()
    {
        var response = new TranslationResponse
        {
            Pairs =
            [
                new() { Source = "a", Bounds = new() { X = 10, Y = 5, Width = 40, Height = 15 } },
                new() { Source = "b", Bounds = new() { X = 5, Y = 25, Width = 70, Height = 15 } },
            ],
        };
        var box = CaptureTranslationPolish.ApplySingleTarget(response, "a b", "译文").Pairs[0].Bounds!;
        Assert.Equal(5, box.X);
        Assert.Equal(5, box.Y);
        Assert.Equal(70, box.Width);
        Assert.Equal(35, box.Height);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ApplySingleTarget_blank_target_keeps_original(string? target)
    {
        var response = new TranslationResponse
        {
            RenderedImageBase64 = "img",
            Pairs = [new TranslationPair { Source = "hi", Target = "有道旧译" }],
        };
        var next = CaptureTranslationPolish.ApplySingleTarget(response, "hi", target!);
        Assert.Same(response, next);
        Assert.Equal("有道旧译", next.Pairs[0].Target);
    }

    [Fact]
    public void ApplySingleTarget_trims_polished_target()
    {
        var response = new TranslationResponse
        {
            Pairs = [new TranslationPair { Source = "hi", Target = "旧" }],
        };
        var next = CaptureTranslationPolish.ApplySingleTarget(response, "hi", "  你好  \n");
        Assert.Equal("你好", next.Pairs[0].Target);
    }

    // ── ApplyPerRegionTargets ────────────────────────────────

    [Fact]
    public void ApplyPerRegionTargets_polishes_each()
    {
        var response = new TranslationResponse
        {
            Pairs =
            [
                new TranslationPair { Source = "A", Target = "旧A" },
                new TranslationPair { Source = "B", Target = "旧B" },
            ],
        };

        var next = CaptureTranslationPolish.ApplyPerRegionTargets(response, ["新A", null]);
        Assert.Equal(2, next.Pairs.Count);
        Assert.Equal("新A", next.Pairs[0].Target);
        Assert.Equal("旧B", next.Pairs[1].Target);
    }

    [Fact]
    public void ApplyPerRegionTargets_restores_bullet_from_source()
    {
        var response = new TranslationResponse
        {
            Pairs =
            [
                new TranslationPair { Source = "System monitor", Target = "系统监视器" },
                new TranslationPair
                {
                    Source = "• New \"Memory and drives\" option",
                    Target = "系统监视器新增“内存和驱动器”选项",
                },
            ],
        };

        var next = CaptureTranslationPolish.ApplyPerRegionTargets(
            response,
            [null, "系统监视器新增“存储和驱动器”选项"]);
        Assert.Equal("系统监视器", next.Pairs[0].Target);
        Assert.Equal("• 系统监视器新增“存储和驱动器”选项", next.Pairs[1].Target);
    }

    // ── PreserveListMarkers ──────────────────────────────────

    [Fact]
    public void PreserveListMarkers_aligned_lines_restore_bullets()
    {
        var source =
            "System monitor\n" +
            "• New memory option\n" +
            "• Cores per row";
        var target =
            "系统监视器\n" +
            "系统监视器新增内存选项\n" +
            "每行核心数可设置";
        var next = CaptureTranslationPolish.PreserveListMarkers(source, target);
        Assert.Equal(
            "系统监视器\n• 系统监视器新增内存选项\n• 每行核心数可设置",
            next);
    }

    [Fact]
    public void PreserveListMarkers_keeps_existing_bullet()
    {
        Assert.Equal(
            "• 已有列表符",
            CaptureTranslationPolish.PreserveListMarkers("• Hello", "• 已有列表符"));
    }

    [Fact]
    public void PreserveListMarkers_dash_marker()
    {
        Assert.Equal(
            "- 中文项",
            CaptureTranslationPolish.PreserveListMarkers("- English item", "中文项"));
    }

    [Fact]
    public void PreserveListMarkers_no_marker_unchanged()
    {
        Assert.Equal(
            "普通译文",
            CaptureTranslationPolish.PreserveListMarkers("Plain source", "普通译文"));
    }

    [Fact]
    public void PreserveListMarkersOnPairs_title_then_bullets()
    {
        var pairs = CaptureTranslationPolish.PreserveListMarkersOnPairs(
        [
            new TranslationPair { Source = "System monitor", Target = "系统监视器" },
            new TranslationPair
            {
                Source = "• New \"Memory and drives\" option for the system monitor",
                Target = "系统监视器新增“存储和驱动器”选项",
            },
            new TranslationPair
            {
                Source = "• The system monitor's \"Cores per matrix row\" can be set",
                Target = "系统监视器的“每矩阵行核心数”可以设置",
            },
        ]);

        Assert.Equal("系统监视器", pairs[0].Target);
        Assert.StartsWith("• ", pairs[1].Target);
        Assert.StartsWith("• ", pairs[2].Target);
        Assert.Contains("存储和驱动器", pairs[1].Target, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyPerRegionTargets_count_mismatch_keeps_original()
    {
        var response = new TranslationResponse
        {
            Pairs =
            [
                new TranslationPair { Source = "A", Target = "旧A" },
                new TranslationPair { Source = "B", Target = "旧B" },
            ],
        };
        var next = CaptureTranslationPolish.ApplyPerRegionTargets(response, ["only-one"]);
        Assert.Same(response, next);
    }

    [Fact]
    public void ApplyPerRegionTargets_blank_entries_keep_youdao()
    {
        var response = new TranslationResponse
        {
            RenderedImageBase64 = "keep",
            Pairs =
            [
                new TranslationPair { Source = "A", Target = "旧A", Bounds = new TranslationBounds { Y = 1 } },
                new TranslationPair { Source = "B", Target = "旧B" },
            ],
        };
        var next = CaptureTranslationPolish.ApplyPerRegionTargets(response, ["", "  "]);
        Assert.Equal("keep", next.RenderedImageBase64);
        Assert.Equal("旧A", next.Pairs[0].Target);
        Assert.Equal("旧B", next.Pairs[1].Target);
        Assert.NotNull(next.Pairs[0].Bounds);
    }

    [Fact]
    public void Repeat_join_and_prefer_are_stable()
    {
        var pairs = new List<TranslationPair>
        {
            new() { Source = "Create", Bounds = new TranslationBounds() },
            new() { Source = "anything", Bounds = new TranslationBounds { Y = 10 } },
        };
        for (var i = 0; i < 5; i++)
        {
            Assert.True(CaptureTranslationPolish.PreferPerRegion(pairs));
            Assert.Equal("Create anything", CaptureTranslationPolish.JoinOcrSources(pairs));
        }
    }

    // ② Live: polish path must produce readable Chinese for the Claude slogan.
    [SkippableFact]
    public async Task Live_Bing_polish_create_anything_reads_chinese()
    {
        TranslatorSettings settings;
        try { settings = new ConfigStore().LoadSettings(); }
        catch (Exception ex) { throw new SkipException("no settings: " + ex.Message); }

        var bing = new BingTranslateClient();
        var text = "Create anything with Claude";
        var (from, to) = LangResolve.Resolve(settings.FromLang, settings.ToLang, text);
        TextTranslationResult r;
        try
        {
            r = await bing.TranslateAsync(text, from, to, settings);
        }
        catch (Exception ex) { throw new SkipException("bing: " + ex.Message); }

        Assert.False(string.IsNullOrWhiteSpace(r.TranslatedText));
        Assert.True(TextScript.LooksChinese(r.TranslatedText), $"expected Chinese gloss, got: {r.TranslatedText}");
        // 有道 OCR-MT 常见「无所不能的创作」；主窗引擎应更接近通顺口语。
        Assert.DoesNotContain("无所不能的创作", r.TranslatedText, StringComparison.Ordinal);
    }
}
