using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del historial de documentos sobre <see cref="LocalStore"/>.</summary>
public sealed class ReadingHistoryAdapter : IReadingHistoryStore
{
    private readonly LocalStore _store;

    public ReadingHistoryAdapter(LocalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public IReadOnlyList<ReadingHistoryEntry> GetRecent(int limit = 50) =>
        _store.GetReadingHistory(limit);

    public void Add(ReadingHistoryEntry entry) => _store.AddReadingHistory(entry);

    public bool Delete(string entryId) => _store.DeleteReadingHistory(entryId);

    public void Clear() => _store.ClearReadingHistory();
}
