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
        // Cierra por completo cualquier sesión anterior antes de crear recursos
        // nuevos. Así ningún fragmento antiguo puede sonar en la lectura nueva.
        await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);

        IReadOnlyList<TextSegment> segments;
        if (preSegmented is not null)
        {
            segments = preSegmented;
        }
        else
        {
            // Límite efectivo: el menor entre lo pedido y lo que el proveedor
            // declara aceptar. La segmentación nunca parte una palabra salvo
            // que supere ese límite (ver LinguisticSegmenter).
            var effectiveMaxLength = request.MaxFragmentLength;
            if (_engine.MaxUtteranceLength is var engineMax and > 0)
                effectiveMaxLength = Math.Min(effectiveMaxLength, engineMax);

            segments = _segmenter.Segment(request.SpokenText, effectiveMaxLength);
        }

        // Validar una vez, antes de abrir la sesión: un Rate/Volume/Pitch
        // inválido debe fallar aquí, no a mitad del productor tras empezar
        // a sonar fragmentos anteriores. (Con el texto ya segmentado: el
        // texto vacío conserva su salida Idle de abajo sin lanzar.)
        if (segments.Count > 0)
            new SpeechRequest(segments[0].Text, request.VoiceId, request.Rate,
                request.Volume, request.Pitch, request.Culture).Validate();

        if (segments.Count == 0)
        {
            Log(DiagnosticLevel.Debug, _states.Generation, "Solicitud sin texto: no se inicia sesión.");
            _states.TryTransition(_states.Generation, PlaybackState.Idle);
            lock (_sync) _activeSegments = null;
            _cursor.Reset(0);
            RaiseStatus(PlaybackState.Idle, string.Empty);
            return;
        }

        // Un worker abandonado al detener sigue usando el sintetizador: se
        // rechaza la lectura nueva hasta que termine, porque dos dueños a la
        // vez corromperían el estado del motor nativo.
        Task? abandoned;
        lock (_sync)
            abandoned = _abandonedWorker;
        if (abandoned is { IsCompleted: false })
            throw new InvalidOperationException(
                "La lectura anterior aún se está cerrando; espera a que termine e inténtalo de nuevo.");

        // Los recursos de la sesión se crean antes de reservar el motor: si
        // una asignación falla, la reserva no queda tomada por una lectura
        // que nunca llegó a empezar.
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var capacity = Math.Clamp(request.PrefetchFragments, 1, 8) + 1;
        var channel = Channel.CreateBounded<PreparedFragment>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });

        // La reserva se toma antes de inicializar la sesión: una prueba de voz
        // en curso termina y restaura el estado del motor; a partir de aquí la
        // lectura es la única dueña del sintetizador hasta que termine o se
        // detenga. La espera es asíncrona y cancelable.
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
            _producerCompleted = false;
            _played = 0;
            _expectedPlayed = segments.Count - startIndex;
            _activeRequest = request;
            _activeCallerToken = ct;
            _activeSegments = segments;
            _playbackFailed = false;
        }
        // La petición siembra el objetivo adaptativo: antes se ignoraba y
        // siempre se arrancaba en 2 aunque el llamador pidiera otro valor.
        _prefetch.Reset(Math.Clamp(request.PrefetchFragments, 1, 8));
        _pauseGate.Open();
        _cursor.Reset(segments.Count, segments[startIndex]);
        _metrics.StartSession(generation, segments.Count, _prefetch.Target);
        Log(DiagnosticLevel.Information, generation,
            $"Sesión iniciada: {segments.Count} fragmentos, desde el {startIndex + 1}, " +
            $"prefetch inicial {_prefetch.Target}.");

        RaiseStatus(PlaybackState.Initializing);
        _states.TryTransition(generation, PlaybackState.Preparing);
        RaiseStatus(PlaybackState.Preparing);

        try
        {
            _engine.SetRate(request.Rate);
            _engine.SetVolume(request.Volume);
            _engine.SetPitch(request.Pitch);

            // La sesión viaja al pipeline como identidad (token, segmentos y
            // handle): el productor ya no lee campos compartidos del motor
            // al arrancar, así que nada de una sesión anterior puede colarse.
            var worker = RunPipelineAsync(channel, segments, session, generation,
                request, session.Token, startIndex);
            lock (_sync) _worker = worker;
        }
        catch (Exception ex)
        {
            // Si la configuración falla, nadie llega a poseer el worker: se
            // cancela y libera el handle aquí (CTS y reserva, una sola vez)
            // para no dejar fugas ni un estado Preparing colgado. También se
            // sueltan petición y segmentos: sin worker, nadie más los limpiaría
            // hasta la siguiente reproducción.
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
            Fail(generation, "No se pudo configurar la reproducción.", ex);
            throw;
        }
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        // Serializada con Play/Stop mediante la misma compuerta de sesión: sin
        // esto, una pausa que ya capturó su generación podía actuar físicamente
        // sobre la salida de una sesión nueva (Stop+Play intermedio) y dejarla
        // congelada en Playing. La revalidación por generación del cuerpo queda
        // como segunda defensa.
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await PauseCoreAsync(ct).ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

    private async Task PauseCoreAsync(CancellationToken ct = default)
    {
        TimeSpan position;
        TimeSpan duration;
        long gateVersion;
        long generation;
        lock (_sync)
        {
            if (!PlaybackStateMachine.CanPause(_states.State))
                return;

            // La generación se captura bajo el mismo lock que valida el estado:
            // leerla tras el await permitiría que un Stop+Play intermedio
            // hiciera que esta pausa actuara sobre la sesión nueva.
            generation = _generation;

            // Cierra cualquier espera anterior y abre una nueva compuerta compartida
            // por productor y consumidor: ni se sintetiza ni se inicia audio en pausa.
            gateVersion = _pauseGate.Close();
        }

        // Leer la posición/duración de la salida puede bloquear o lanzar: se hace
        // fuera del lock para no retenerlo mientras se consulta el dispositivo.
        position = SafeOutputPosition();
        duration = SafeOutputDuration();
        _cursor.SetPausedPosition(position, duration);

        // Revalidación de la generación justo antes de tocar la salida: un
        // Stop+Play intermedio no debe recibir la pausa de la sesión vieja.
        if (generation != Interlocked.Read(ref _generation))
        {
            _pauseGate.OpenIfCurrent(gateVersion);
            return;
        }

        var paused = false;
        try
        {
            await _output.PauseAsync(ct).ConfigureAwait(false);
            paused = true;
        }
        catch (OperationCanceledException)
        {
            // La cancelación llegó antes de pausar: se reabre la compuerta para
            // que el pipeline no quede esperando una reanudación que no existirá.
            _pauseGate.OpenIfCurrent(gateVersion);
            throw;
        }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, "No se pudo pausar la salida de audio.", true, ex));
        }

        if (!paused)
        {
            // La salida sigue sonando: se reabre la compuerta para no bloquear el
            // pipeline y no se declara una pausa que no existe.
            _pauseGate.OpenIfCurrent(gateVersion);
            return;
        }

        if (_states.TryTransition(generation, PlaybackState.Paused))
        {
            Log(DiagnosticLevel.Information, generation, "Reproducción pausada.");
            RaiseStatus(PlaybackState.Paused);
        }
        else
        {
            // La sesión terminó o entró en detención entre la comprobación y la
            // pausa física: la compuerta no puede quedar cerrada para siempre
            // (la siguiente sesión llamaría a Open, pero un pipeline aún vivo
            // que espere aquí quedaría bloqueado sin nadie que lo reanude).
            _pauseGate.OpenIfCurrent(gateVersion);
        }
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        // Misma serialización que PauseAsync: la reanudación física y la
        // apertura de la compuerta deben ser atómicas frente a Stop+Play.
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await ResumeCoreAsync(ct).ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

    private async Task ResumeCoreAsync(CancellationToken ct = default)
    {
        long generation;
        lock (_sync)
        {
            if (_states.State != PlaybackState.Paused)
                return;

            // Misma captura anticipada que en PauseAsync: la reanudación solo
            // puede abrir la compuerta y cambiar el estado de SU generación.
            generation = _generation;
        }

        // Solo se abre la compuerta si la reanudación llegó a buen fin. Una
        // cancelación del llamador o un fallo real de la salida conservan la
        // pausa (y la compuerta cerrada) para poder reintentar: abrirla sin
        // haber reanudado el reproductor físico dejaba el audio congelado con
        // el estado en Playing, y en pausa diferida reanudaba contra la
        // cancelación del llamador.
        // Misma revalidación que en Pause: no reanudar la salida de una sesión
        // nueva en nombre de la que se pausó (la compuerta ya se abre en el
        // finally solo para la generación vigente).
        if (generation != Interlocked.Read(ref _generation))
            return;

        var releaseGate = false;
        try
        {
            await _output.ResumeAsync(ct).ConfigureAwait(false);
            releaseGate = true;
        }
        catch (OperationCanceledException)
        {
            // Sin reanudar físicamente: la compuerta sigue cerrada y el estado
            // sigue en Paused, así que un nuevo ResumeAsync puede intentarlo.
            throw;
        }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id, "No se pudo reanudar la salida de audio.", true, ex));
            // Se conserva Paused para que el usuario pueda reintentar.
            return;
        }
        finally
        {
            // Solo la generación que se pausó puede abrir la compuerta: abrirla
            // tras un Stop+Play liberaría la pausa de la sesión nueva.
            if (releaseGate && generation == Interlocked.Read(ref _generation))
                _pauseGate.Open();
        }

        if (_states.TryTransition(generation, PlaybackState.Playing))
        {
            Log(DiagnosticLevel.Information, generation, "Reproducción reanudada.");
            RaiseStatus(PlaybackState.Playing);
        }
    }
}
