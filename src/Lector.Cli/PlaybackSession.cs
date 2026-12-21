using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Cli;

/// <summary>
/// Espera el final de una lectura y traduce los estados del reproductor a mensajes de
/// consola. La salida, el tiempo máximo y el propio reproductor se inyectan, de modo
/// que la sesión puede probarse sin SAPI ni una consola real.
/// </summary>
public sealed class PlaybackSession
{
    private readonly ISpeechPlaybackEngine _playback;
    private readonly TextWriter _output;
    private readonly TimeSpan _timeout;

    public PlaybackSession(ISpeechPlaybackEngine playback, TextWriter output, TimeSpan timeout)
    {
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _timeout = timeout;
    }

    public async Task<PlaybackState> PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var completed = new TaskCompletionSource<PlaybackState>(TaskCreationOptions.RunContinuationsAsynchronously);
        // El reproductor emite "Stopped" al limpiar una sesión anterior antes de empezar.
        // Solo se acepta un estado terminal después de haber visto el arranque real.
        // Los eventos pueden llegar desde hilos distintos: 'started' se protege con candado.
        var started = false;
        var seenGeneration = 0L;
        // Generación de la sesión anterior (0 si es la primera): sus eventos
        // tardíos no pueden considerarse el arranque de esta lectura.
        var baseGeneration = _playback.CurrentStatus.SessionGeneration;
        var stateGate = new object();
        EventHandler<PlaybackStatus>? handler = null;
        handler = (_, status) =>
        {
            lock (stateGate)
            {
                // Una sesión previa aún desenrollándose puede publicar Playing y
                // después su terminal: sin descartarla, esta lectura terminaría
                // con el estado de la anterior. La generación 0 se deja pasar
                // (motores/pruebas que no informan generación).
                if (baseGeneration > 0 && status.SessionGeneration <= baseGeneration)
                    return;
                // Un estado con generación menor que la máxima observada pertenece
                // a una sesión anterior que terminó tarde: hay que ignorarlo sobre
                // todo si ya empezó la sesión nueva (started no basta para eso).
                if (status.SessionGeneration < seenGeneration)
                    return;
                if (status.SessionGeneration > seenGeneration)
                    seenGeneration = status.SessionGeneration;
                // Buffering/Paused también son arranque real de ESTA sesión: un
                // motor que muestra Buffering antes del primer Playing (síntesis
                // lenta) no debe dejar la sesión esperando un terminal que su
                // guarda `started` descartaría hasta el timeout.
                if (status.State is PlaybackState.Initializing or PlaybackState.Preparing
                    or PlaybackState.Buffering or PlaybackState.Playing or PlaybackState.Paused)
                    started = true;
                // Failed y Error son el mismo error terminal (ver PlaybackStateMachine.IsFailure).
                if (!started || !(status.State is PlaybackState.Completed or PlaybackState.Stopped
                    or PlaybackState.Idle || PlaybackStateMachine.IsFailure(status.State)))
                    return;
            }
            completed.TrySetResult(status.State);
        };

        _playback.StatusChanged += handler;
        try
        {
            await _playback.PlayAsync(request, ct).ConfigureAwait(false);

            // Texto vacío (o sin fragmentos): el motor publica Idle y no hay
            // arranque que esperar; sin este atajo la sesión aguardaba al
            // timeout completo antes de devolver el control. Si ya llegó un
            // estado terminal, manda ese (la comprobación de Idle es solo el
            // caso sin ningún evento terminal y sin texto que reproducir).
            if (!completed.Task.IsCompleted && _playback.State == PlaybackState.Idle &&
                string.IsNullOrWhiteSpace(request.SpokenText))
            {
                _output.WriteLine("[lectura finalizada: Idle]");
                return PlaybackState.Idle;
            }

            var final = await completed.Task.WaitAsync(_timeout, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                _output.WriteLine("[lectura cancelada]");
                return PlaybackState.Stopped;
            }

            _output.WriteLine(final == PlaybackState.Completed
                ? "[lectura terminada]"
                : $"[lectura finalizada: {final}]");
            return final;
        }
        catch (OperationCanceledException)
        {
            _output.WriteLine("[lectura cancelada]");
            return PlaybackState.Stopped;
        }
        catch (TimeoutException)
        {
            // No dejar audio sonando mientras el prompt vuelve a aceptar comandos.
            // La detención no debe heredar la cancelación del llamador: es la
            // limpieza del timeout y tiene que completarse aunque ct esté cancelado.
            await _playback.StopAsync(CancellationToken.None).ConfigureAwait(false);
            _output.WriteLine("[lectura detenida: se superó el tiempo máximo]");
            return PlaybackState.Stopped;
        }
        finally
        {
            _playback.StatusChanged -= handler;
        }
    }
}
