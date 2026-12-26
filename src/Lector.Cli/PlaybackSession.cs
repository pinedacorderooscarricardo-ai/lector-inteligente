using System.Globalization;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Cli;

/// <summary>Motivo real por el que terminó una lectura de consola.</summary>
public enum PlaybackCompletionReason
{
    Completed,
    Idle,
    Cancelled,
    StoppedByUser,
    TimedOut,
    Failed
}

/// <summary>
/// Resultado de una lectura: estado final del motor y motivo que permite
/// distinguir una finalización natural de una detención o un timeout.
/// </summary>
public sealed record PlaybackResult(PlaybackState FinalState, PlaybackCompletionReason Reason)
{
    public bool IsTimedOut => Reason == PlaybackCompletionReason.TimedOut;
}

/// <summary>
/// Espera el final de una lectura y traduce los estados del reproductor a mensajes de
/// consola. La salida, el tiempo máximo y el propio reproductor se inyectan, de modo
/// que la sesión puede probarse sin SAPI ni una consola real. El límite es de duración
/// total desde el inicio, por lo que una lectura pausada también lo agota y se detiene
/// al vencer.
/// </summary>
public sealed class PlaybackSession
{
    /// <summary>Límite predeterminado de duración total de una lectura.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(30);

    /// <summary>Variable de entorno con el límite en minutos (número positivo).</summary>
    public const string TimeoutEnvironmentVariable = "LECTOR_CLI_TIMEOUT_MINUTES";

    private readonly ISpeechPlaybackEngine _playback;
    private readonly TextWriter _output;
    private readonly TimeSpan _timeout;

    public PlaybackSession(ISpeechPlaybackEngine playback, TextWriter output, TimeSpan timeout)
    {
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
                "El tiempo máximo de reproducción debe ser mayor que cero.");
        _timeout = timeout;
    }

    /// <summary>
    /// Resuelve el límite configurado en minutos. Un valor vacío usa el predeterminado;
    /// un valor no numérico, no positivo o demasiado grande se rechaza (nunca se
    /// interpreta como "sin límite").
    /// </summary>
    public static TimeSpan ResolveTimeout(string? configuredMinutes)
    {
        if (string.IsNullOrWhiteSpace(configuredMinutes))
            return DefaultTimeout;

        if (!double.TryParse(configuredMinutes.Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var minutes)
            || double.IsNaN(minutes) || double.IsInfinity(minutes)
            || minutes <= 0 || minutes > TimeSpan.MaxValue.TotalMinutes)
        {
            throw new ArgumentOutOfRangeException(nameof(configuredMinutes), configuredMinutes,
                $"El tiempo máximo de reproducción debe ser un número positivo de minutos " +
                $"(variable {TimeoutEnvironmentVariable}).");
        }

        var timeout = TimeSpan.FromMinutes(minutes);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(configuredMinutes), configuredMinutes,
                $"El tiempo máximo de reproducción debe ser un número positivo de minutos " +
                $"(variable {TimeoutEnvironmentVariable}).");
        }
        return timeout;
    }

    public async Task<PlaybackResult> PlayAsync(PlaybackRequest request, CancellationToken ct = default)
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
                return new PlaybackResult(PlaybackState.Idle, PlaybackCompletionReason.Idle);
            }

            var final = await completed.Task.WaitAsync(_timeout, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                _output.WriteLine("[lectura cancelada]");
                return new PlaybackResult(PlaybackState.Stopped, PlaybackCompletionReason.Cancelled);
            }

            if (final == PlaybackState.Completed)
            {
                _output.WriteLine("[lectura terminada]");
                return new PlaybackResult(final, PlaybackCompletionReason.Completed);
            }

            var reason = final switch
            {
                PlaybackState.Idle => PlaybackCompletionReason.Idle,
                PlaybackState.Stopped => PlaybackCompletionReason.StoppedByUser,
                _ => PlaybackCompletionReason.Failed
            };
            _output.WriteLine($"[lectura finalizada: {final}]");
            return new PlaybackResult(final, reason);
        }
        catch (OperationCanceledException)
        {
            _output.WriteLine("[lectura cancelada]");
            return new PlaybackResult(PlaybackState.Stopped, PlaybackCompletionReason.Cancelled);
        }
        catch (TimeoutException)
        {
            // No dejar audio sonando mientras el prompt vuelve a aceptar comandos.
            // La detención no debe heredar la cancelación del llamador: es la
            // limpieza del timeout y tiene que completarse aunque ct esté cancelado.
            await _playback.StopAsync(CancellationToken.None).ConfigureAwait(false);
            _output.WriteLine("[lectura detenida: se superó el tiempo máximo]");
            return new PlaybackResult(PlaybackState.Stopped, PlaybackCompletionReason.TimedOut);
        }
        finally
        {
            _playback.StatusChanged -= handler;
        }
    }
}
