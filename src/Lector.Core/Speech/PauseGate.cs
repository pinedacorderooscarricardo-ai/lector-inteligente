namespace Lector.Core.Speech;

/// <summary>
/// Compuerta compartida por el productor y el consumidor de una lectura. Mientras está
/// cerrada, ambos esperan antes de sintetizar o iniciar audio. Cada cierre devuelve una
/// versión para que una pausa fallida no abra por error una compuerta más reciente.
/// </summary>
internal sealed class PauseGate
{
    private readonly object _sync = new();
    private TaskCompletionSource? _signal;
    private long _version;

    /// <summary>Cierra la compuerta y devuelve la versión de este cierre.</summary>
    public long Close()
    {
        lock (_sync)
        {
            _signal?.TrySetResult();
            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return ++_version;
        }
    }

    /// <summary>Abre la compuerta actual, si la hay.</summary>
    public void Open()
    {
        lock (_sync)
        {
            _signal?.TrySetResult();
            _signal = null;
        }
    }

    /// <summary>Abre la compuerta solo si sigue siendo la del cierre indicado.</summary>
    public void OpenIfCurrent(long version)
    {
        lock (_sync)
        {
            if (version != _version)
                return;

            _signal?.TrySetResult();
            _signal = null;
        }
    }

    /// <summary>¿Está cerrada ahora mismo? Permite revalidar tras una espera ya satisfecha.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_sync)
                return _signal is not null && !_signal.Task.IsCompleted;
        }
    }

    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? pending;
            lock (_sync)
            {
                if (_signal is null || _signal.Task.IsCompleted)
                    return;
                pending = _signal.Task;
            }

            await pending.WaitAsync(ct).ConfigureAwait(false);
        }
    }
}
