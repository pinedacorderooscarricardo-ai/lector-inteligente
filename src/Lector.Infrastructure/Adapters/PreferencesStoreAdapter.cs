using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage;

namespace Lector.Infrastructure.Adapters;

/// <summary>Puente de preferencias: la lectura es breve y la escritura sale del hilo de UI.</summary>
public sealed class PreferencesStoreAdapter : IPreferencesStore
{
    private readonly LocalStore _store;

    public PreferencesStoreAdapter(LocalStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public T? Get<T>(string key) => _store.GetSetting<T>(key);

    /// <summary>
    /// Los errores de persistencia se propagan al llamador: es <c>MainViewModel.PersistAsync</c>
    /// quien decide cómo informarlos. Tragarlos aquí dejaba ese manejo inalcanzable.
    /// </summary>
    public Task SetAsync<T>(string key, T value, CancellationToken ct = default) =>
        Task.Run(() => _store.SetSetting(key, value!), ct);
}
