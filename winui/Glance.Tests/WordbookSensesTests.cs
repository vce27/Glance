using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class WordbookSensesTests
{
    [Fact]
    public void Senses_survive_save_and_legacy_entries_can_be_enriched()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-senses-test-" + Guid.NewGuid());
        try
        {
            var store = new WordbookStore(dir);
            var entry = store.Upsert("record", "记录");
            var lookup = new DictLookup
            {
                Phonetic = "/rɪˈkɔːd/",
                Senses = [new() { Pos = "n.", Meaning = "记录；唱片" }, new() { Pos = "v.", Meaning = "录制；记载" }],
                Alternatives = ["记下"],
            };
            Assert.True(store.UpdateLookup(entry.Id, lookup));
            var saved = Assert.Single(new WordbookStore(dir).Load());
            Assert.Equal(2, saved.Senses.Count);
            Assert.Contains("v.  录制；记载", WordbookStore.FormatSenses(saved));
            Assert.Contains("网络  记下", WordbookStore.FormatSenses(saved));
            Assert.False(store.UpdateLookup("missing", lookup));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
