using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

public sealed partial class DirectSpeechPlaybackEngine
{
    /// <summary>
    /// Cuerpo de <see cref="PlayAsync"/> sin la compuerta de sesión (el llamador la
    /// tiene tomada): arranca una sesión nueva desde <paramref name="startIndex"/>
    /// (0 salvo en un salto, que reanuda a mitad conservando la petición).
    /// <paramref name="preSegmented"/> es la segmentación de la sesión vigente
    /// cuando el llamador es un salto: reutilizarla evita repetir O(documento)
    /// sobre todo el texto en cada salto.
    /// </summary>
    private async Task PlayCoreAsync(PlaybackRequest request, CancellationToken ct, int startIndex,
        IReadOnlyList<TextSegment>? preSegmented = null)
    {
        await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);

        IReadOnlyList<TextSegment> segments;
        if (preSegmented is not null)
        {
            segments = preSegmented;
        }
        else
        {
            var effectiveMaxLength = request.MaxFragmentLength;
            if (_engine.MaxUtteranceLength is var engineMax and > 0)
                effectiveMaxLength = Math.Min(effectiveMaxLength, engineMax);

            segments = _segmenter.Segment(request.SpokenText, effectiveMaxLength);
        }

        // Validar una vez, antes de crear la sesión/reserva: un Rate/Volume/Pitch
        // inválido debe fallar de forma síncrona desde PlayAsync, no a mitad del
        // worker tras haber publicado Preparing/Playing y fallado en cada
        // fragmento. (Con el texto ya segmentado: el vacío conserva su salida Idle.)
        if (segments.Count > 0)
            new SpeechRequest(segments[0].Text, request.VoiceId, request.Rate,
                request.Volume, request.Pitch, request.Culture).Validate();

        if (segments.Count == 0)
        {
            // Igual que el motor con búfer: un Play vacío no deja el estado
            // y los conteos obsoletos de la lectura anterior.
            var currentGeneration = _states.Generation;
            lock (_sync)
            {
                _currentText = string.Empty;
                _currentFragment = 0;
                _totalFragments = 0;
                _activeSegments = null;
            }
            Transition(currentGeneration, PlaybackState.Idle, string.Empty, 0, 0);
            return;
        }

        // El CTS se crea antes de reservar el motor: si falla, la reserva no
        // queda tomada por una lectura que nunca llegó a empezar.
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // La reserva dura toda la lectura; si una prueba de voz está en curso,
        // PlayAsync espera de forma asíncrona a que restaure el motor.
        IDisposable engineLease;
        try
        {
            engineLease = await _coordinator.AcquirePlaybackAsync(_engine.Id, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            lifetime.Dispose();
            throw;
        }

        if (!_states.TryBegin(out var generation))
        {
            engineLease.Dispose();
            lifetime.Dispose();
            throw new InvalidOperationException("Ya hay una reproducción activa.");
        }

        var session = new PlaybackSessionHandle(generation, lifetime, engineLease);

        lock (_sync)
        {
            _session = session;
            _generation = generation;
            _currentFragment = startIndex;
            _totalFragments = segments.Count;
            _activeRequest = request;
            _activeCallerToken = ct;
            _activeSegments = segments;
        }
        _pauseGate.Open();
        Log(DiagnosticLevel.Information, generation,
            $"Sesión iniciada: {segments.Count} fragmentos, desde el {startIndex + 1}.");

        try
        {
            _engine.SetRate(request.Rate);
            _engine.SetVolume(request.Volume);
            _engine.SetPitch(request.Pitch);
        }
        catch (Exception ex)
        {
            // Mismo cierre que el motor con búfer: sin esto, un fallo de
            // configuración dejaba el CTS/reserva sin liberar y el estado
            // atascado en Initializing para siempre. También se sueltan petición
            // y segmentos: sin worker, nadie más los limpiaría.
            session.Cancel();
            session.DisposeLifetime();
            lock (_sync)
            {
                if (ReferenceEquals(_session, session)) _session = null;
                _activeRequest = null;
                _activeSegments = null;
                _activeCallerToken = default;
            }
            session.ReleaseLease();
            ReportError(new SpeechError(_engine.Id,
                "No se pudo configurar la reproducción.", false, ex));
            Transition(generation, PlaybackState.Failed, segments[startIndex].Text,
                startIndex, segments.Count);
            throw;
        }

        Transition(generation, PlaybackState.Preparing, segments[startIndex].Text,
            startIndex, segments.Count);
        // El motor de SAPI (y cualquier motor síncrono) puede bloquear al llamador
        // dentro de RunAsync; el worker se lanza en el pool para que PlayAsync
        // nunca se quede esperando a que termine la lectura.
        // CancellationToken.None explícito: si el token se cancelara antes de
        // arrancar el worker, RunAsync no ejecutaría su limpieza y la sesión
        // quedaría en Preparing. La cancelación la observa RunAsync en cada paso.
        var workerTask = Task.Run(
            () => RunAsync(segments, session, request, generation, startIndex),
            CancellationToken.None);
        lock (_sync) _worker = workerTask;
    }

    private async Task RunAsync(IReadOnlyList<TextSegment> segments, PlaybackSessionHandle session,
        PlaybackRequest request, long generation, int startIndex)
    {
        var ct = session.Token;
        try
        {
            var failed = false;
            for (var i = startIndex; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await _pauseGate.WaitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                // Igual que en el motor con búfer: una pausa que cierre la
                // compuerta tras la espera no debe invertirse a Playing.
                while (_pauseGate.IsClosed)
                {
                    await _pauseGate.WaitAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }

                var segment = segments[i];
                if (_states.StateOf(generation) != PlaybackState.Paused &&
                    Transition(generation, PlaybackState.Playing, segment.Text, i, segments.Count))
                {
                    Log(DiagnosticLevel.Debug, generation, $"Fragmento {i + 1} de {segments.Count}.");
                }

                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                // UN solo intento por fragmento, a propósito: SpeakAsync no
                // informa de cuánto llegó a sonar antes de fallar, así que
                // reintentar puede repetir en voz alta la parte ya oída. Si el
                // fragmento falla se salta y la lectura continúa con el
                // siguiente (como el motor con búfer); el fallo queda registrado
                // y el estado final es Failed, nunca un Completed falso.
                var spokenOk = await RetryPolicy.TryAsync(0,
                    token => _engine.SpeakAsync(spoken, token),
                    (attempt, ex) => ReportError(new SpeechError(_engine.Id,
                        $"Error al reproducir el fragmento {i + 1}: {UserFacingErrors.Describe(ex)}",
                        false, ex)),
                    ct).ConfigureAwait(false);

                if (!spokenOk)
                {
                    // La cancelación del llamador no es un fallo de la lectura: se
                    // propaga para que el estado termine en Stopped, no en Failed.
                    if (ct.IsCancellationRequested)
                        ct.ThrowIfCancellationRequested();

                    failed = true;
                    continue;
                }
            }

            ct.ThrowIfCancellationRequested();

            var (text, current, total) = Snapshot();
            // Cierre atómico desde Paused: el puente Paused→Playing→Completed
            // perdía el estado terminal si una pausa aterrizaba entre pasos.
            var target = failed ? PlaybackState.Failed : PlaybackState.Completed;
            // TryFinish es el cierre atómico desde Paused; si no aplica (p. ej.
            // desde Playing ya lo cubre, desde Preparing la tabla general
            // tampoco llega a Completed), se intenta la tabla general. Ambas
            // vías publican con la misma atomicidad transición+evento.
            var published = TryFinishAndPublish(generation, target, failed ? text : string.Empty, current, total);
            if (!published)
                published = Transition(generation, target, failed ? text : string.Empty, current, total);
            if (published)
            {
                Log(failed ? DiagnosticLevel.Warning : DiagnosticLevel.Information, generation,
                    failed ? "Lectura terminada con fragmentos fallidos." : "Lectura completada.");
            }
        }
        catch (OperationCanceledException)
        {
            Log(DiagnosticLevel.Information, generation, "Lectura cancelada.");
            var (_, current, total) = Snapshot();
            // StopAsync ya ha pasado a Stopping y publicará Stopped al terminar el
            // worker; si la cancelación vino del token del llamador, se cierra aquí.
            if (_states.StateOf(generation) is not (PlaybackState.Stopping or PlaybackState.Stopped))
            {
                _states.TryBeginStop(generation);
                Transition(generation, PlaybackState.Stopped, string.Empty, current, total);
            }
        }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, UserFacingErrors.Describe(ex), false, ex));
            var (text, current, total) = Snapshot();
            Transition(generation, PlaybackState.Failed, text, current, total);
        }
        finally
        {
            // Al terminar (bien o mal) la sesión deja de ser dueña del worker y
            // de su handle. Solo se retiran los campos si siguen siendo de ESTA
            // generación: un finally tardío no puede borrar el worker de una
            // lectura nueva. Si StopCoreAsync ganó la carrera ya liberó el
            // handle y estos intentos no hacen nada (exactamente una vez).
            lock (_sync)
            {
                if (generation == _states.Generation)
                {
                    _worker = null;
                    if (ReferenceEquals(_session, session))
                    {
                        _session = null;
                        _activeRequest = null;
                        _activeSegments = null;
                        _activeCallerToken = default;
                    }
                }
            }
            session.DisposeLifetime();

            // También al terminar de forma natural: el catálogo de voces vuelve a
            // poder usar el motor en cuanto la lectura deja de sintetizar.
            session.ReleaseLease();
        }
    }
}
