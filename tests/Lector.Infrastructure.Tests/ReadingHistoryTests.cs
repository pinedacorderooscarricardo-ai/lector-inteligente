using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class ReadingHistoryTests
{
    private static ReadingHistoryAdapter CreateAdapter(out LocalStore store)
    {
        store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        return new ReadingHistoryAdapter(store);
    }

    private static ReadingHistoryEntry Entry(string id, string path, long ticks) =>
        new(id, Path.GetFileName(path), path, "txt", false, ticks);

    [Fact]
    public void Add_AndGetRecent_MostRecentFirst()
    {
        var adapter = CreateAdapter(out var store);
        using (store)
        {
            adapter.Add(Entry("1", @"C:\docs\a.txt", 100));
            adapter.Add(Entry("2", @"C:\docs\b.txt", 200));

            var recent = adapter.GetRecent();

            Assert.Equal(new[] { "2", "1" }, recent.Select(e => e.Id).ToArray());
            Assert.Equal(@"C:\docs\b.txt", recent[0].SourcePath);
        }
    }

    [Fact]
    public void Add_SamePath_RefreshesInsteadOfDuplicating()
    {
        var adapter = CreateAdapter(out var store);
        using (store)
        {
            adapter.Add(Entry("1", @"C:\docs\a.txt", 100));
            adapter.Add(Entry("2", @"C:\docs\a.txt", 300));

            var recent = adapter.GetRecent();

            Assert.Single(recent);
            Assert.Equal("2", recent[0].Id);
        }
    }

    [Fact]
    public void Add_SamePathWithDifferentCasing_DoesNotDuplicate()
    {
        // En Windows «C:\Docs\A.txt» y «c:\docs\a.txt» son el mismo archivo.
        var adapter = CreateAdapter(out var store);
        using (store)
        {
            adapter.Add(Entry("1", @"C:\Docs\A.txt", 100));
            adapter.Add(Entry("2", @"c:\docs\a.txt", 300));

            var recent = adapter.GetRecent();

            Assert.Single(recent);
            Assert.Equal("2", recent[0].Id);
        }
    }

    [Fact]
    public void Add_BeyondCap_DiscardsOldest()
    {
        var adapter = CreateAdapter(out var store);
        using (store)
        {
            for (var i = 0; i < LocalStore.MaxReadingHistoryEntries + 5; i++)
                adapter.Add(Entry($"id{i}", $@"C:\docs\f{i}.txt", i));

            var recent = adapter.GetRecent(500);

            Assert.Equal(LocalStore.MaxReadingHistoryEntries, recent.Count);
            Assert.Equal("id54", recent[0].Id);
            Assert.DoesNotContain(recent, e => e.Id == "id0");
        }
    }

    [Fact]
    public void DeleteAndClear_Work()
    {
        var adapter = CreateAdapter(out var store);
        using (store)
        {
            adapter.Add(Entry("1", @"C:\docs\a.txt", 100));
            adapter.Add(Entry("2", @"C:\docs\b.txt", 200));

            Assert.True(adapter.Delete("1"));
            Assert.False(adapter.Delete("1"));
            Assert.Single(adapter.GetRecent());

            adapter.Clear();
            Assert.Empty(adapter.GetRecent());
        }
    }

    [Fact]
    public void History_SurvivesReopen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        using (var store = new LocalStore(path))
        {
            new ReadingHistoryAdapter(store).Add(Entry("1", @"C:\docs\a.txt", 100));
        }

        using var reopened = new LocalStore(path);
        var recent = new ReadingHistoryAdapter(reopened).GetRecent();

        Assert.Single(recent);
        Assert.Equal(@"C:\docs\a.txt", recent[0].SourcePath);
    }
}
