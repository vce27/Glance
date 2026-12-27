using Glance.Core;
using Xunit;

namespace Glance.Tests;

public class TranslationHistoryTests
{
    [Fact]
    public void Remove_deletes_only_the_selected_entry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance-history-test-" + Guid.NewGuid());
        try
        {
            var store = new TranslationHistoryStore(dir);
            store.Add("one", "一");
            store.Add("two", "二");
            var entry = store.Load().Single(e => e.Source == "one");
            Assert.True(store.Remove(entry));
            Assert.False(store.Remove(entry));
            Assert.Equal("two", Assert.Single(new TranslationHistoryStore(dir).Load()).Source);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
