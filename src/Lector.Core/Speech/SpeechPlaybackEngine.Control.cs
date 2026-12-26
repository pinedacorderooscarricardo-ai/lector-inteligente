using System.Diagnostics;
using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

public sealed partial class SpeechPlaybackEngine
{
    public async Task StopAsync(CancellationToken ct = default)
    {
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    /// <summary>
    /// Salta fragmentos dentro de la sesión vigente: detiene el pipeline actual
    /// (cancelando síntesis y salida, como un Stop) y reanuda desde el fragmento
    /// destino con la misma petición, voz y token del llamador originales. Serializado
    /// con Play/Pause/Resume/Stop por la compuerta de sesión; si la sesión terminó
    /// de forma natural entre la captura del destino y la detención, no se reinicia
    /// nada (el estado terminal no es Stopped y manda). Saltar desde Paused reanuda
    /// la reproducción desde el destino.
    /// </summary>
    public async Task SkipAsync(int fragmentDelta, CancellationToken ct = default)
    {
        if (fragmentDelta == 0)
            return;

        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            PlaybackRequest? request;
            CancellationToken callerToken;
            IReadOnlyList<TextSegment>? segments;
            int target;
            lock (_sync)
            {
                request = _activeRequest;
                callerToken = _activeCallerToken;
                segments = _activeSegments;
                var cursor = _cursor.Take();
                if (request is null || cursor.Total == 0 ||
                    !PlaybackStateMachine.IsActive(_states.State))
                    return;

                // Suma en long: un delta extremo (int.MaxValue) desbordaba a
                // negativo y llevaba al inicio en vez de al último fragmento.
                target = (int)Math.Clamp((long)cursor.Current + fragmentDelta, 0, cursor.Total - 1);
                if (target == cursor.Current)
                    return;
            }

            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
            if (_states.State != PlaybackState.Stopped)
                return;

            await PlayCoreAsync(request, callerToken, target, segments).ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    /// <summary>
    /// Salta párrafos dentro de la sesión vigente con el mismo reinicio seguro que
    /// <see cref="SkipAsync"/>: detiene el pipeline (cancelando síntesis y salida) y
    /// reanuda desde el primer fragmento del párrafo destino. La resolución del
    /// destino vive en <see cref="ParagraphNavigation"/>.
    /// </summary>
    public async Task SkipParagraphAsync(int paragraphDelta, CancellationToken ct = default)
    {
        if (paragraphDelta == 0)
            return;

        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            PlaybackRequest? request;
            CancellationToken callerToken;
            IReadOnlyList<TextSegment>? segments;
            int target;
            lock (_sync)
            {
                request = _activeRequest;
                callerToken = _activeCallerToken;
                segments = _activeSegments;
                var cursor = _cursor.Take();
                if (request is null || cursor.Total == 0 ||
                    !PlaybackStateMachine.IsActive(_states.State))
                    return;

                var resolved = ParagraphNavigation.ResolveTarget(
                    cursor.Current, cursor.Total, _activeSegments, paragraphDelta);
                if (resolved is not int destination)
                    return;
                target = destination;
            }

            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
            if (_states.State != PlaybackState.Stopped)
                return;

            await PlayCoreAsync(request, callerToken, target, segments).ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    /// <summary>
    /// Detiene la sesión actual. Debe llamarse con <see cref="_sessionGate"/> tomado
    /// (o desde <see cref="PlayAsync"/>, que ya lo tiene) para no crear dos sesiones
    /// simultáneas.
    /// </summary>
    private async Task StopCoreAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var generation = Interlocked.Read(ref _generation);
        var wasActive = PlaybackStateMachine.IsActive(_states.State);
        if (wasActive)
            _states.TryBeginStop(generation);

        // El worker puede liberar el handle al terminar su sesión: el intercambio
        // atómico evita quedarse con una sesión ya liberada y la cancelación
        // tolera la carrera restante entre el intercambio y la liberación.
        var session = Interlocked.Exchange(ref _session, null);
        session?.Cancel();

        _pauseGate.Open();

        // La síntesis pendiente se cancela en el motor nativo, no solo en el token:
        // Android y Windows pueden seguir escribiendo audio después de cancelar.
        try
        {
            _engine.Stop();
        }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex));
        }

        try
        {
            await _output.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(new SpeechError(_engine.Id, "Error al detener la salida de audio.", true, ex));
        }

        Task? worker;
        lock (_sync)
        {
            worker = _worker;
            _worker = null;
        }
        if (worker is not null)
            await AwaitWorkerAsync(worker).ConfigureAwait(false);

        // Cobertura para sesiones sin worker o cuyo finally no llegó a ejecutarse:
        // la liberación es idempotente y solo afecta al handle detenido (los
        // segmentos ya no viven en un campo compartido: viajan en el pipeline y
        // el motor no retiene los textos de la última lectura hasta el próximo Play).
        session?.DisposeLifetime();
        session?.ReleaseLease();
        // La sesión detenida ya no puede saltar: se sueltan las referencias a la
        // petición y a los segmentos para que un documento extenso no quede
        // retenido tras detener. SkipAsync/SkipParagraphAsync capturan lo que
        // necesitan antes de llamar aquí y nadie más lee estos campos.
        lock (_sync)
        {
            _activeRequest = null;
            _activeSegments = null;
            _activeCallerToken = default;
        }
        _prefetch.Reset();
        _metrics.RecordStopResponse(sw.Elapsed, _prefetch.Target);

        // Cierre terminal único: si el worker ya publicó Stopped (p. ej. por la
        // cancelación del token del llamador), TryCompleteStop no repite el evento;
        // solo acepta el paso real Stopping → Stopped.
        if (wasActive && _states.TryCompleteStop(generation))
        {
            Log(DiagnosticLevel.Information, generation,
                $"Sesión detenida en {sw.ElapsedMilliseconds} ms.");
            RaiseStatus(PlaybackState.Stopped, string.Empty);
        }
    }

    /// <summary>
    /// Espera al worker de la sesión detenida con un plazo. Si no termina (un
    /// proveedor que ignora la cancelación) no se puede dejar el sintetizador con
    /// dos dueños: el worker queda en cuarentena y las lecturas nuevas se
    /// rechazan hasta que termine.
    /// </summary>
    private async Task AwaitWorkerAsync(Task worker)
    {
        try
        {
            await worker.WaitAsync(_workerStopTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_sync)
                _abandonedWorker = worker;

            // Se observa su final (incluida una excepción) para retirar la
            // cuarentena sin dejar la tarea sin observar.
            _ = worker.ContinueWith(t =>
            {
                _ = t.Exception;
                lock (_sync)
                {
                    if (ReferenceEquals(_abandonedWorker, worker))
                        _abandonedWorker = null;
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            ReportError(new SpeechError(_engine.Id,
                $"La lectura anterior no terminó al detenerse en {_workerStopTimeout.TotalSeconds:0.#} s; se bloquean lecturas nuevas hasta que cierre.",
                true));
        }
        catch (Exception ex) when (ex is OperationCanceledException) { /* esperado */ }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, UserFacingErrors.Describe(ex), false, ex));
        }
    }

    /// <summary>
    /// Si la cancelación la originó el token del llamador (no StopAsync), nadie ha
    /// detenido la salida nativa. Se hace aquí sin esperar a este propio worker,
    /// porque esperarlo desde dentro sería un bloqueo mutuo.
    /// </summary>
    private async Task CleanupAbortedSessionAsync()
    {
        if (_states.State is PlaybackState.Stopping or PlaybackState.Stopped)
            return;

        try { _engine.Stop(); }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex));
        }

        try { await _output.StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(new SpeechError(_engine.Id, "Error al detener la salida de audio.", true, ex));
        }
    }

    /// <summary>
    /// Cierra una sesión cuyo pipeline terminó sin excepción pero con el token del
    /// llamador ya cancelado (o con una detención en curso). Sin esta transición el
    /// estado podía quedarse en Playing/Buffering/Paused para siempre: la rama de
    /// cancelación normal solo se ejecuta cuando <see cref="Task.WhenAll"/> lanza.
    /// </summary>
    internal static void FinishCanceledPipeline(PlaybackStateMachine states, long generation,
        Action<PlaybackState> raiseStatus)
    {
        var state = states.StateOf(generation);
        // Terminal: nada que corregir. Stopping: StopCoreAsync ya completa la
        // secuencia y publica Stopped; adelantarse duplicaría el evento.
        if (PlaybackStateMachine.IsTerminal(state) || state == PlaybackState.Stopping)
            return;

        // Desde Playing/Buffering/Paused/Preparing solo se llega a Stopped
        // pasando por Stopping: la máquina de estados lo exige.
        states.TryTransition(generation, PlaybackState.Stopping);
        if (states.TryTransition(generation, PlaybackState.Stopped))
            raiseStatus(PlaybackState.Stopped);
    }
}
