using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

public sealed partial class DirectSpeechPlaybackEngine
{
    /// <summary>
    /// Pausa diferida: marca el punto de parada y deja terminar el fragmento actual.
    /// No se llama a <c>ISpeechEngine.Stop()</c> para no destruirlo.
    /// </summary>
    public Task PauseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var generation = _states.Generation;
        if (!PlaybackStateMachine.CanPause(_states.StateOf(generation)))
            return Task.CompletedTask;

        var gateVersion = _pauseGate.Close();
        lock (_sync)
        {
            // Las versiones de la compuerta solo crecen. Si dos pausas se solapan,
            // una escritura tardía de la más antigua no debe retroceder la versión:
            // Resume abriría una compuerta que ya no es la actual y la reproducción
            // quedaría bloqueada para siempre.
            if (gateVersion > _pauseGateVersion)
                _pauseGateVersion = gateVersion;
        }

        var (text, current, total) = Snapshot();

        // Transición y publicación son atómicas (ver Transition): un Stop
        // concurrente o bien gana antes (la transición falla, no se publica
        // Paused y se deshace la compuerta) o bien después (Paused ya quedó
        // publicado antes de Stopping). Antes el Publish posterior a la
        // transición podía sobrescribir los contadores de una sesión nueva.
        if (!Transition(generation, PlaybackState.Paused, text, current, total))
        {
            _pauseGate.OpenIfCurrent(gateVersion);
        }
        else
        {
            Log(DiagnosticLevel.Information, generation, "Reproducción pausada.");
        }

        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        long generation;
        long gateVersion;
        lock (_sync)
        {
            generation = _states.Generation;
            gateVersion = _pauseGateVersion;
            if (_states.StateOf(generation) != PlaybackState.Paused)
                return Task.CompletedTask;
        }

        // Solo se abre la compuerta que esta pausa cerró: si un Stop+Play+Pausa
        // intermedio abrió otra, OpenIfCurrent no toca la suya. La publicación
        // posterior queda además acotada por la generación en Transition.
        if (generation == _states.Generation)
            _pauseGate.OpenIfCurrent(gateVersion);

        var (text, current, total) = Snapshot();
        // Si StopAsync ya pasó a Stopping, TryTransition rechaza Paused -> Playing
        // y no se publica el estado que aparentemente reanudó la lectura.
        if (Transition(generation, PlaybackState.Playing, text, current, total))
            Log(DiagnosticLevel.Information, generation, "Reproducción reanudada.");
        return Task.CompletedTask;
    }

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
    /// Salta fragmentos dentro de la sesión vigente: detiene el ciclo actual (como
    /// un Stop) y reanuda desde el fragmento destino con la misma petición, voz y
    /// token del llamador originales. Serializado con Play/Stop por la compuerta de
    /// sesión; si la sesión terminó de forma natural entre la captura del destino y
    /// la detención, no se reinicia nada. Saltar desde Paused reanuda la lectura
    /// desde el destino. A diferencia de la pausa (diferida), el salto sí interrumpe
    /// el fragmento en curso vía <c>ISpeechEngine.Stop()</c> del Stop interno.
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
                if (request is null || _totalFragments == 0 ||
                    !PlaybackStateMachine.IsActive(_states.State))
                    return;

                // Suma en long para que un delta extremo no desborde a negativo.
                target = (int)Math.Clamp((long)_currentFragment + fragmentDelta, 0, _totalFragments - 1);
                if (target == _currentFragment)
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
    /// <see cref="SkipAsync"/>: detiene el ciclo actual y reanuda desde el primer
    /// fragmento del párrafo destino (ver <see cref="ParagraphNavigation"/>).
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
                if (request is null || _totalFragments == 0 ||
                    !PlaybackStateMachine.IsActive(_states.State))
                    return;

                var resolved = ParagraphNavigation.ResolveTarget(
                    _currentFragment, _totalFragments, _activeSegments, paragraphDelta);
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

    /// <summary>Detiene la sesión actual. Debe llamarse con <see cref="_sessionGate"/> tomado.</summary>
    private async Task StopCoreAsync(CancellationToken ct)
    {
            var sw = Stopwatch.StartNew();
            var generation = _states.Generation;
            var wasActive = PlaybackStateMachine.IsActive(_states.StateOf(generation));
            if (wasActive)
                _states.TryBeginStop(generation);

            // Intercambio atómico como en el motor con búfer: el finally del
            // worker puede retirar y liberar el handle en paralelo, y su
            // cancelación tolera esa carrera.
            var session = Interlocked.Exchange(ref _session, null);
            session?.Cancel();

            _pauseGate.Open();

            try { _engine.Stop(); }
            catch (Exception ex)
            {
                ReportError(new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex));
            }

            Task? worker;
            lock (_sync)
            {
                worker = _worker;
                _worker = null;
            }
            if (worker is not null)
            {
                try { await worker.ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException) { /* esperado */ }
                catch (Exception ex)
                {
                    ReportError(new SpeechError(_engine.Id, UserFacingErrors.Describe(ex), false, ex));
                }
            }

            session?.DisposeLifetime();
            // Idempotente y acotada a ESTA sesión: si el worker ya liberó la
            // reserva, aquí no se toca la de una lectura nueva.
            session?.ReleaseLease();
            if (wasActive)
            {
                var (_, current, total) = Snapshot();
                // Cierre terminal único: si el worker ya publicó Stopped (p. ej.
                // por la cancelación del token del llamador) no se repite el evento.
                if (TryCompleteStopAndPublish(generation, PlaybackState.Stopped,
                        string.Empty, current, total))
                {
                    Log(DiagnosticLevel.Information, generation,
                        $"Sesión detenida en {sw.ElapsedMilliseconds} ms.");
                }
            }

            // Después de la transición terminal (que aún usa _activeSegments para
            // la posición por párrafo), la sesión detenida ya no puede saltar: se
            // sueltan petición y segmentos para no retener el documento. Los saltos
            // capturan lo necesario antes de llamar a StopCoreAsync.
            lock (_sync)
            {
                _activeRequest = null;
                _activeSegments = null;
                _activeCallerToken = default;
            }
    }
}
