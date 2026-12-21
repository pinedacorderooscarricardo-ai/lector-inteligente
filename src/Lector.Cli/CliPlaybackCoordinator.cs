namespace Lector.Cli;

/// <summary>
/// Mantiene una reproducción en segundo plano para que el bucle interactivo siga
/// leyendo comandos (pausa, reanudar, detener, estado) mientras suena el audio.
/// Solo admite una lectura simultánea, igual que el reproductor subyacente.
/// </summary>
public sealed class CliPlaybackCoordinator
{
    private readonly object _sync = new();
    private Task? _current;
    private CancellationTokenSource? _cancel;

    public bool IsBusy
    {
        get { lock (_sync) return _current is { IsCompleted: false }; }
    }

    /// <summary>
    /// Inicia la operación sin esperar a que termine. Devuelve false si ya hay una.
    /// La operación recibe un token que <see cref="StopAsync"/> cancela: sin él,
    /// una parada pedida antes de que la lectura llegue al motor se perdía y el
    /// llamador esperaba a que terminara el documento entero.
    /// </summary>
    public bool TryStart(Func<CancellationToken, Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (_sync)
        {
            if (_current is { IsCompleted: false })
                return false;

            // La ejecución anterior (completada o fallida retenida) ya terminó.
            _cancel?.Dispose();
            var cancel = _cancel = new CancellationTokenSource();
            var task = Task.Run(() => operation(cancel.Token));
            _current = task;
            // Al terminar sin fallo se limpia el campo. Si la operación FALLÓ, en
            // cambio, la tarea se RETIENE en _current (con IsCompleted ya true,
            // así IsBusy es false y puede arrancarse otra): quien llame después
            // a WaitAsync recibe la excepción real en vez de un Task completado
            // en silencio, y leer .Exception aquí evita además que la excepción
            // quede sin observar si nadie llega a esperar. Antes Clear borraba
            // también la tarea fallida y el fallo desaparecía.
            _ = task.ContinueWith(
                completed =>
                {
                    if (completed.IsFaulted)
                        _ = completed.Exception;
                    else
                        Clear(completed);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return true;
        }
    }

    /// <summary>
    /// Espera a la operación en curso (o a la última fallida retenida, si aún no
    /// se ha arrancado otra): si falló, la excepción se propaga al llamador.
    /// </summary>
    public Task WaitAsync()
    {
        lock (_sync) return _current ?? Task.CompletedTask;
    }

    /// <summary>Solicita la parada y espera a que la reproducción en curso termine.</summary>
    public async Task StopAsync(Func<Task> stop, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stop);

        Task? current;
        CancellationTokenSource? cancel;
        lock (_sync)
        {
            current = _current;
            cancel = _cancel;
        }
        if (current is null || current.IsCompleted)
            return;

        // Primero se cancela la lectura y después se pide parar el audio: si la
        // tarea aún no había llegado al motor, la cancelación evita que empiece.
        try { cancel?.Cancel(); }
        catch (ObjectDisposedException) { /* la tarea terminó y se limpió */ }

        await stop().ConfigureAwait(false);
        try
        {
            await current.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // La lectura cancelada termina así, y el llamador puede dejar de esperar:
            // en ambos casos la reproducción ya recibió la orden de parar.
        }
    }

    private void Clear(Task task)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_current, task))
                return;
            _current = null;
            _cancel?.Dispose();
            _cancel = null;
        }
    }
}
