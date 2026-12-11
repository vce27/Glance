using System.Text.Json;
using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class YoudaoDictParseTests
{
    [Fact]
    public void Ce_caihong_has_pos_and_multi_sense_gloss_like_youdao()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "youdao-ce-caihong.json"));
        using var doc = JsonDocument.Parse(json);
        var hit = YoudaoDictClient.ParseRoot(doc.RootElement, "彩虹");
        Assert.NotNull(hit);
        Assert.Contains("cǎi hóng", hit!.Phonetic, StringComparison.OrdinalIgnoreCase);

        Assert.NotEmpty(hit.Senses);
        var first = hit.Senses[0];
        Assert.Equal("n.", first.Pos);
        Assert.Contains("rainbow", first.Meaning, StringComparison.OrdinalIgnoreCase);
        // Must keep Chinese multi-sense gloss from #tran — not just the English headword.
        Assert.Contains("；", first.Meaning);
        Assert.True(first.Meaning.Length > "rainbow".Length + 4);

        Assert.Contains(hit.Alternatives, a => a.Equals("rainbow", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MainPage_dict_panel_shows_network_row_not_alt_chips_only()
    {
        var body = TestSource.MethodBody(
            TestSource.Fixture("MainPage.xaml.cs"),
            "private void ApplyDict");
        Assert.Contains("Pos = \"网络\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("showAlts = senses.Count == 0", body, StringComparison.Ordinal);
        Assert.DoesNotContain("DictAltBlock", body, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Live_lookup_caihong_matches_youdao_shape()
    {
        DictLookup? hit;
        try { hit = await new YoudaoDictClient().LookupAsync("彩虹"); }
        catch (Exception ex) { throw new SkipException("network: " + ex.Message); }

        Skip.If(hit is null, "dict api blocked");
        Assert.Equal("n.", hit!.Senses[0].Pos);
        Assert.Contains("rainbow", hit.Senses[0].Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("；", hit.Senses[0].Meaning);
    }
}
