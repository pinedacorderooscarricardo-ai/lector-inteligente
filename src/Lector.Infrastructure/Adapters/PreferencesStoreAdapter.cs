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
    // Cola acotada: si el almacén está bloqueado (hasta busy_timeout), una cola
    // ilimitada acumularía escrituras sin tope. Al llenarse, el productor espera
    // hueco en WriteAsync en lugar de crecer; las preferencias son cambios
    // esporádicos y caben de sobra.
    internal const int DefaultQueueCapacity = 64;
    private readonly LocalStore _store;
    private readonly Channel<WriteRequest> _writes;
    private readonly Task _writerLoop;
    private int _disposed;

    public PreferencesStoreAdapter(LocalStore store, int queueCapacity = DefaultQueueCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(queueCapacity);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _writes = Channel.CreateBounded<WriteRequest>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _writerLoop = Task.Run(WriteLoopAsync);
    }

    public T? Get<T>(string key) => _store.GetSetting<T>(key);

    /// <summary>
    /// Espera máxima de un volcado síncrono: el bloqueo de escritura de SQLite
    /// más margen para la transacción y el volcado del WAL.
    /// </summary>
    public TimeSpan FlushTimeout =>
        TimeSpan.FromMilliseconds(LocalStore.BusyTimeoutMilliseconds + 5_000);

    /// <summary>Escrituras esperando al consumidor (para probar que la cola está acotada).</summary>
    internal int QueuedWrites => _writes.Reader.Count;

    /// <summary>
    /// Encola la escritura (esperando hueco si la cola está llena). El token solo
    /// decide si se llega a encolar: SQLite no puede interrumpir una transacción
    /// ya iniciada, así que una escritura encolada siempre termina (con éxito o
    /// con error).
    /// </summary>
    public async Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        var request = new WriteRequest(key, value,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await EnqueueAsync(request, ct).ConfigureAwait(false);
        await request.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>Barrera: termina cuando se han aplicado todas las escrituras anteriores.</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await EnqueueAsync(new WriteRequest(null, null, barrier), ct).ConfigureAwait(false);
        await barrier.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task EnqueueAsync(WriteRequest request, CancellationToken ct)
    {
        try
        {
            await _writes.Writer.WriteAsync(request, ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw new ObjectDisposedException(nameof(PreferencesStoreAdapter));
        }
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
        // La espera cubre busy_timeout: con 5 s fijos se perdían escrituras
        // cuando otra conexión retenía el bloqueo hasta el límite de SQLite.
        try { _writerLoop.Wait(FlushTimeout); }
        catch (AggregateException) { /* escrituras fallidas ya reportadas a sus llamadores */ }
    }

    private sealed record WriteRequest(string? Key, object? Value, TaskCompletionSource Completion);
}
