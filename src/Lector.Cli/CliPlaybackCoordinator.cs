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

    public bool IsBusy
    {
        get { lock (_sync) return _current is { IsCompleted: false }; }
    }

    /// <summary>Inicia la operación sin esperar a que termine. Devuelve false si ya hay una.</summary>
    public bool TryStart(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (_sync)
        {
            if (_current is { IsCompleted: false })
                return false;

            var task = Task.Run(operation);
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
        lock (_sync) current = _current;
        if (current is null || current.IsCompleted)
            return;

        await stop().ConfigureAwait(false);
        try
        {
            await current.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // El llamador dejó de esperar; la reproducción ya recibió la orden de parar.
        }
    }

    private void Clear(Task task)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_current, task))
                _current = null;
        }
    }
}
