using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reproductor para motores que reproducen directamente cada fragmento (por ejemplo,
/// la API de voz de MAUI cuando no hay búfer de audio disponible). La pausa es
/// <em>diferida</em>: no cancela el fragmento en curso, sino que espera a que termine
/// antes de detenerse en el límite natural del fragmento. Así la reanudación nunca
/// reinicia una frase a mitad. Se mantiene como fallback documentado; el motor
/// preferido es <see cref="SpeechPlaybackEngine"/> con salida de audio real.
/// </summary>
public sealed class DirectSpeechPlaybackEngine : ISpeechPlaybackEngine
{
    private readonly ISpeechEngine _engine;
    private readonly ITextSegmenter _segmenter;
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly IDiagnosticsSink _diagnostics;
    private readonly object _sync = new();
    // UNA compuerta para Play y Stop: con dos, un Stop externo podía colarse
    // entre el arranque de Play y la asignación del worker, no ver nada que
    // detener y dejar sonando una lectura que el usuario acababa de parar.
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PauseGate _pauseGate = new();
    // La misma máquina acotada por generación que usa el motor con búfer: evita
    // que un evento tardío (o un Resume concurrente con un Stop) publique Playing
    // después de Stopped/Failed.
    private readonly PlaybackStateMachine _states = new();

    // Identidad de la sesión vigente (CTS + reserva del motor, como en el motor
    // con búfer): liberar la sesión vieja solo toca lo suyo, nunca lo nuevo.
    private volatile PlaybackSessionHandle? _session;
    private Task? _worker;
    private readonly object _publishSync = new();
    // Generación de la sesión vigente; se escribe junto a _session bajo _sync y
    // se publica en cada PlaybackStatus (ver CurrentStatus/Publish).
    private long _generation;
    private long _pauseGateVersion;
    private int _disposed;
    // Petición y token del llamador de la sesión vigente (bajo _sync): el salto
    // los reutiliza para reanudar desde el fragmento destino con la misma voz.
    private PlaybackRequest? _activeRequest;
    private CancellationToken _activeCallerToken;
    private IReadOnlyList<TextSegment>? _activeSegments;
    private string _currentText = string.Empty;
    private int _currentFragment;
    private int _totalFragments;

    public DirectSpeechPlaybackEngine(ISpeechEngine engine, ITextSegmenter? segmenter = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _segmenter = segmenter ?? new LinguisticSegmenter();
        _coordinator = coordinator ?? new SpeechEngineCoordinator();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
    }

    public PlaybackState State => _states.State;

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            lock (_sync)
            {
                var (paragraph, paragraphs, start, length) =
                    PositionLocked(_currentFragment, _totalFragments);
                return new PlaybackStatus(state, _currentFragment, _totalFragments,
                    PlaybackProgress.Fraction(_currentFragment, _totalFragments),
                    _currentText, SessionGeneration: _generation,
                    CurrentParagraph: paragraph, TotalParagraphs: paragraphs,
                    FragmentStartIndex: start, FragmentLength: length);
            }
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Sin este gate, dos llamadas concurrentes podían sobrescribir la sesión y
        // el worker: el primer worker quedaba sin token cancelable ni referencia.
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await PlayCoreAsync(request, ct, 0).ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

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

    private (string Text, int Current, int Total) Snapshot()
    {
        lock (_sync)
            return (_currentText, _currentFragment, _totalFragments);
    }

    /// <summary>
    /// Posición de párrafo y rango de caracteres del fragmento indicado. Si el
    /// segmentador no declaró párrafos, cada fragmento cuenta como uno (mismo
    /// criterio que <see cref="ParagraphNavigation"/>).
    /// </summary>
    private (int Paragraph, int TotalParagraphs, int StartIndex, int Length) PositionLocked(
        int current, int total)
    {
        if (_activeSegments is { } segments && total == segments.Count &&
            current >= 0 && current < total)
        {
            var segment = segments[current];
            return segment.ParagraphCount > 0
                ? (segment.ParagraphIndex, segment.ParagraphCount, segment.StartIndex, segment.Length)
                : (current, total, segment.StartIndex, segment.Length);
        }
        return (0, 0, 0, 0);
    }

    /// <summary>
    /// Cambia de estado, actualiza la instantánea visible y publica el evento
    /// como una unidad frente a otras transiciones: la secuencia de eventos
    /// nunca muestra Playing/Paused de una sesión después del Stopped de la
    /// siguiente. Los suscriptores se invocan dentro de <see cref="_publishSync"/>
    /// (reentrante en el mismo hilo): no deben bloquearse esperando a este motor.
    /// </summary>
    private bool Transition(long generation, PlaybackState state, string text, int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.Transition);

    private bool TryFinishAndPublish(long generation, PlaybackState state, string text, int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.Finish);

    private bool TryCompleteStopAndPublish(long generation, PlaybackState state, string text,
        int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.CompleteStop);

    private enum PublishMode { Transition, Finish, CompleteStop }

    private bool PublishTransition(long generation, PlaybackState state, string text,
        int current, int total, PublishMode mode)
    {
        lock (_publishSync)
        {
            var accepted = mode switch
            {
                PublishMode.Finish => _states.TryFinish(generation, state),
                PublishMode.CompleteStop => _states.TryCompleteStop(generation),
                _ => _states.TryTransition(generation, state)
            };
            if (!accepted)
                return false;

            lock (_sync)
            {
                _currentText = text;
                _currentFragment = current;
                _totalFragments = total;
            }

            var (paragraph, paragraphs, start, length) = PositionLocked(current, total);
            Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
                PlaybackProgress.Fraction(current, total), text,
                SessionGeneration: generation,
                CurrentParagraph: paragraph, TotalParagraphs: paragraphs,
                FragmentStartIndex: start, FragmentLength: length)));
            return true;
        }
    }

    /// <summary>
    /// Diagnóstico estructurado de una sesión: la generación identifica y
    /// correlaciona la operación y el texto del usuario nunca se registra.
    /// </summary>
    private void Log(DiagnosticLevel level, long generation, string message, Exception? exception = null) =>
        Safe(() => _diagnostics.Log(level, nameof(DirectSpeechPlaybackEngine),
            $"[sesión {generation}] {message}", exception));

    /// <summary>Embudo de errores del motor: avisa a la UI y deja rastro de diagnóstico.</summary>
    private void ReportError(SpeechError error)
    {
        Safe(() => ErrorOccurred?.Invoke(this, error));
        Log(error.IsRecoverable ? DiagnosticLevel.Warning : DiagnosticLevel.Error,
            _states.Generation, $"{error.EngineId}: {error.Message}", error.Exception);
    }

    /// <summary>Un suscriptor que lanza no debe romper el worker ni la máquina de estados.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el reproductor */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        Log(DiagnosticLevel.Debug, _states.Generation, "Motor liberado.");

        // El motor inyectado pertenece al composition root (contenedor MAUI o CLI):
        // el reproductor solo libera lo que creó él mismo.
        _sessionGate.Dispose();
    }
}
