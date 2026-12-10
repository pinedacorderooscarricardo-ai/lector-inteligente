using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage;

namespace Lector.Infrastructure.Adapters;

/// <summary>
/// Puente de preferencias sobre SQLite. Las escrituras se encolan en un canal único
/// y las aplica un solo consumidor en orden FIFO: antes cada setter abría su propio
/// <c>Task.Run</c> y dos cambios rápidos de la misma clave podían confirmarse
/// invertidos, dejando en disco el valor viejo. La lectura es breve y síncrona.
/// </summary>
public sealed class PreferencesStoreAdapter : IPreferencesStore, IDisposable, IAsyncDisposable
{
    private readonly LocalStore _store;
    private readonly Channel<WriteRequest> _writes;
    private readonly Task _writerLoop;
    private int _disposed;

    public PreferencesStoreAdapter(LocalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _writes = Channel.CreateUnbounded<WriteRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _writerLoop = Task.Run(WriteLoopAsync);
    }

    public T? Get<T>(string key) => _store.GetSetting<T>(key);

    /// <summary>
    /// Encola la escritura. El token solo decide si se llega a encolar: SQLite no
    /// puede interrumpir una transacción ya iniciada, así que una escritura
    /// encolada siempre termina (con éxito o con error).
    /// </summary>
    public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);

        var request = new WriteRequest(key, value,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!_writes.Writer.TryWrite(request))
            return Task.FromException(new ObjectDisposedException(nameof(PreferencesStoreAdapter)));
        return request.Completion.Task;
    }

    /// <summary>Barrera: termina cuando se han aplicado todas las escrituras anteriores.</summary>
    public Task FlushAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);

        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_writes.Writer.TryWrite(new WriteRequest(null, null, barrier)))
            return Task.FromException(new ObjectDisposedException(nameof(PreferencesStoreAdapter)));
        return barrier.Task.WaitAsync(ct);
    }

    private async Task WriteLoopAsync()
    {
        await foreach (var request in _writes.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (request.Key is null)
            {
                request.Completion.TrySetResult();
                continue;
            }

            try
            {
                _store.SetSetting(request.Key, request.Value);
                request.Completion.TrySetResult();
            }
            catch (Exception ex)
            {
                // El fallo es de esa escritura, no del bucle: las siguientes siguen.
                request.Completion.TrySetException(ex);
            }
        }
    }

    /// <summary>
    /// Cierra la cola y espera a que se apliquen las escrituras pendientes. Tras esto
    /// el adaptador queda inservible (las nuevas escrituras fallan de inmediato).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _writes.Writer.TryComplete();
        await _writerLoop.ConfigureAwait(false);
    }

    /// <summary>
    /// Cierre síncrono para contenedores que solo liberan de forma síncrona: espera
    /// acotada a que se vacíe la cola en lugar de lanzar por no poder liberar.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _writes.Writer.TryComplete();
        // 5 s alineado con busy_timeout de SQLite: una sola transacción legítima
        // puede agotar ese tiempo; con 2 s se perdía en el volcado de cierre.
        try { _writerLoop.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { /* escrituras fallidas ya reportadas a sus llamadores */ }
    }

    private sealed record WriteRequest(string? Key, object? Value, TaskCompletionSource Completion);
}
