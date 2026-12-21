using System.Diagnostics;
using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reproductor continuo basado en un único productor (síntesis) y un único consumidor
/// (salida de audio) comunicados por un canal acotado. Nunca compiten varios procesos
/// por el dispositivo, la pregeneración se limita con la capacidad del canal y con un
/// objetivo adaptativo, los streams se liberan siempre y la detención es totalmente
/// asíncrona. Una generación impide que eventos de una lectura anterior alteren la
/// lectura vigente.
/// </summary>
public sealed class SpeechPlaybackEngine : ISpeechPlaybackEngine, IPlaybackMetricsProvider
{
    private const int MaxSynthesisRetries = 2;

    private readonly ISpeechEngine _engine;
    private readonly IAudioOutput _output;
    private readonly ITextSegmenter _segmenter;
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly object _sync = new();
    private readonly PlaybackCursor _cursor = new();
    private readonly PlaybackMetricsRecorder _metrics = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PlaybackStateMachine _states = new();
    private readonly AdaptivePrefetchController _prefetch = new(2, 1, 8);
    private readonly PauseGate _pauseGate = new();

    // Identidad de la sesión vigente: posee su CTS enlazado y la reserva del
    // sintetizador durante toda la lectura (mientras dure, el catálogo de voces
    // no puede enumerar, probar ni cambiar la voz del motor). El intercambio es
    // atómico y la liberación exactamente una vez vive en el handle, no repartida
    // entre Play/Stop/finally: una sesión antigua que termina tarde solo puede
    // liberar lo suyo (ver PlaybackSessionHandle).
    private volatile PlaybackSessionHandle? _session;
    private Task? _worker;
    // Worker que no terminó dentro del plazo de parada: se retiene para no
    // solapar dos sesiones sobre el mismo sintetizador y se rechazan lecturas
    // nuevas hasta que termine.
    private Task? _abandonedWorker;
    private TimeSpan _workerStopTimeout = TimeSpan.FromSeconds(15);
    private long _generation;
    private volatile bool _producerCompleted;
    private int _played;
    // Fragmentos que deben sonar para declarar Completed: en un reinicio por
    // salto (SkipAsync) la sesión arranca a mitad y solo cuentan los restantes.
    private int _expectedPlayed;
    // Petición y token del llamador de la sesión vigente (bajo _sync): el salto
    // los reutiliza para reanudar desde el fragmento destino con la misma voz.
    private PlaybackRequest? _activeRequest;
    private CancellationToken _activeCallerToken;
    // Segmentación de la sesión vigente (bajo _sync): el salto por párrafo resuelve
    // el destino sobre los mismos fragmentos que está reproduciendo.
    private IReadOnlyList<TextSegment>? _activeSegments;
    private bool _playbackFailed;
    private readonly SynthesisRetry _synthesisRetry;
    private readonly IDiagnosticsSink _diagnostics;

    public SpeechPlaybackEngine(ISpeechEngine engine, IAudioOutput output, ITextSegmenter? segmenter = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _segmenter = segmenter ?? new LinguisticSegmenter();
        _coordinator = coordinator ?? new SpeechEngineCoordinator();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
        _synthesisRetry = new SynthesisRetry(_engine, MaxSynthesisRetries,
            error => ReportError(error));
    }

    public PlaybackState State => _states.State;

    public PlaybackMetrics CurrentMetrics => _metrics.Snapshot();

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            var (position, duration) = OutputPosition(state);
            var cursor = _cursor.Take();
            return new PlaybackStatus(state, cursor.Current, cursor.Total,
                PlaybackProgress.Fraction(cursor.Current, cursor.Total),
                cursor.Text, null, position, duration,
                Interlocked.Read(ref _generation),
                cursor.ParagraphIndex, cursor.TotalParagraphs,
                cursor.StartIndex, cursor.Length);
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    /// <summary>
    /// Plazo máximo de espera al worker al detener. Las pruebas lo acortan; en
    /// producción es holgado para no cortar una detención normal.
    /// </summary>
    internal TimeSpan WorkerStopTimeout
    {
        get => _workerStopTimeout;
        set => _workerStopTimeout = value;
    }

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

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

    private async Task RunPipelineAsync(Channel<PreparedFragment> channel,
        IReadOnlyList<TextSegment> segments, PlaybackSessionHandle session, long generation,
        PlaybackRequest request, CancellationToken ct, int startIndex)
    {
        try
        {
            // La transición a Buffering se publica antes de arrancar productor y
            // consumidor: con un proveedor síncrono (síntesis y salida que completan
            // sin ceder el hilo) el consumidor podía publicar Playing y, justo
            // después, esta línea lo sobrescribía con un Buffering obsoleto.
            if (_states.TryTransition(generation, PlaybackState.Buffering))
                RaiseStatus(PlaybackState.Buffering);

            var producer = ProduceAsync(channel, segments, request, ct, startIndex);
            var consumer = ConsumeAsync(channel, generation, ct);

            // Si una mitad falla o se cancela, la otra debe enterarse: un
            // productor muerto deja al consumidor esperando para siempre y
            // viceversa. Se observa la primera que termina (WhenAny) y solo si
            // terminó mal se cancela la sesión por su handle; si terminó bien
            // no se cancela nada (el productor acaba porque el texto se agotó
            // mientras el consumidor aún drena la cola). Sin tareas de vigía
            // abandonadas: ambas mitades se observan siempre con WhenAll.
            var first = await Task.WhenAny(producer, consumer).ConfigureAwait(false);
            if (first.IsFaulted || first.IsCanceled)
                session.Cancel();

            await Task.WhenAll(producer, consumer).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _states.StateOf(generation) == PlaybackState.Stopping)
            {
                FinishCanceledPipeline(_states, generation,
                    state => RaiseStatus(state, string.Empty));
                Log(DiagnosticLevel.Information, generation, "Lectura cancelada o detenida.");
                return;
            }

            var played = Volatile.Read(ref _played);
            var pending = channel.Reader.Count;
            if (_playbackFailed)
            {
                Fail(generation, "La reproducción terminó con errores de salida.");
            }
            else if (played == Volatile.Read(ref _expectedPlayed) && pending == 0)
            {
                // Completed solo si no queda audio en la cola y se reproducen todos.
                // TryFinish es atómico desde Paused: el puente en dos pasos
                // (Paused→Playing→Completed) perdía el estado terminal si la
                // pausa aterrizaba entre ambas transiciones.
                if (_states.TryFinish(generation, PlaybackState.Completed))
                {
                    RaiseStatus(PlaybackState.Completed, string.Empty);
                    Log(DiagnosticLevel.Information, generation,
                        $"Lectura completada: {played} fragmentos reproducidos.");
                }
            }
            else
            {
                Fail(generation, "La reproducción terminó con fragmentos pendientes.");
            }
        }
        catch (OperationCanceledException)
        {
            await CleanupAbortedSessionAsync().ConfigureAwait(false);
            Log(DiagnosticLevel.Information, generation, "Lectura cancelada: el pipeline terminó por cancelación.");
            if (_states.StateOf(generation) is not (PlaybackState.Stopping or PlaybackState.Stopped))
            {
                // Desde Playing/Paused/Buffering solo se llega a Stopped pasando por
                // Stopping; la máquina de estados lo exige también aquí.
                _states.TryTransition(generation, PlaybackState.Stopping);
                if (_states.TryTransition(generation, PlaybackState.Stopped))
                    RaiseStatus(PlaybackState.Stopped, string.Empty);
            }
        }
        catch (Exception ex)
        {
            await CleanupAbortedSessionAsync().ConfigureAwait(false);
            Fail(generation, UserFacingErrors.Describe(ex), ex);
        }
        finally
        {
            channel.Writer.TryComplete();
            await DrainAsync(channel.Reader).ConfigureAwait(false);

            lock (_sync)
            {
                // Solo se retiran los campos si siguen siendo de ESTA sesión:
                // un finally tardío no puede borrar el worker ni el handle de
                // una lectura nueva que ya hubiera empezado.
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _activeRequest = null;
                    _activeSegments = null;
                    _activeCallerToken = default;
                }
                if (generation == Interlocked.Read(ref _generation))
                    _worker = null;
            }

            // La sesión ya no usará el sintetizador ni el token: se liberan
            // exactamente una vez (handle) incluso si terminó por error. Si
            // StopCoreAsync ya los liberó, estos segundos intentos no hacen nada.
            session.DisposeLifetime();
            session.ReleaseLease();
            _metrics.CompleteSession(_prefetch.Target);
        }
    }

    private async Task ProduceAsync(Channel<PreparedFragment> channel,
        IReadOnlyList<TextSegment> segments, PlaybackRequest request, CancellationToken ct,
        int startIndex)
    {
        var mismatchReported = false;
        try
        {
            for (var i = startIndex; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                // Límite adaptativo: como máximo 'target' fragmentos preparados.
                await _prefetch.WaitForCapacityAsync(() => channel.Reader.Count, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                var segment = segments[i];
                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                var clock = Stopwatch.StartNew();
                var audio = await _synthesisRetry.SynthesizeAsync(spoken, i, ct).ConfigureAwait(false);
                clock.Stop();

                if (audio is null)
                {
                    // Sin audio no hay síntesis que medir: registrarla inflaría
                    // SynthesizedFragments y el tiempo medio con reintentos y
                    // esperas que no produjeron nada.
                    _metrics.RecordSkippedSynthesis();
                    continue;
                }

                _prefetch.RecordSynthesis(clock.Elapsed);
                _metrics.RecordSynthesis(clock.Elapsed, _prefetch.Target);

                try
                {
                    // La inspección es solo diagnóstico (métricas): su fallo no
                    // debe descartar un fragmento perfectamente reproducible.
                    bool inspected;
                    WavFormatInfo format;
                    try { inspected = WavFormatInspector.TryRead(audio, out format); }
                    catch (Exception ex)
                    {
                        inspected = false;
                        format = default;
                        if (!mismatchReported)
                        {
                            mismatchReported = true;
                            ReportError(new SpeechError(_engine.Id,
                                $"No se pudo inspeccionar el formato de un fragmento: {UserFacingErrors.Describe(ex)}",
                                true, ex));
                        }
                    }

                    if (inspected &&
                        _metrics.TryAcceptFormat(format))
                    {
                        _metrics.RecordFormatMismatch();
                        if (!mismatchReported)
                        {
                            mismatchReported = true;
                            ReportError(new SpeechError(_engine.Id,
                                "Los fragmentos no comparten el mismo formato WAV; cada uno se reproduce de forma independiente.",
                                true));
                        }
                    }

                    await channel.Writer.WriteAsync(new PreparedFragment(segment, audio), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Incluye cancelación y cierre del canal: ningún stream
                    // creado puede quedar abandonado, y un fallo al liberarlo
                    // no debe enmascarar la excepción original.
                    await SafeDisposeAsync(audio).ConfigureAwait(false);
                    throw;
                }

                _metrics.RecordPrefetchPeak(channel.Reader.Count);
            }
        }
        finally
        {
            _producerCompleted = true;
            channel.Writer.TryComplete();
        }
    }

    private async Task ConsumeAsync(Channel<PreparedFragment> channel, long generation, CancellationToken ct)
    {
        DateTimeOffset? previousEnd = null;
        var first = true;

        try
        {
            while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                if (channel.Reader.Count == 0 && !_producerCompleted &&
                    _states.StateOf(generation) == PlaybackState.Playing &&
                    _states.TryTransition(generation, PlaybackState.Buffering))
                {
                    RaiseStatus(PlaybackState.Buffering);
                }

                while (channel.Reader.TryRead(out var fragment))
                {
                    // Desde que se retira de la cola, el stream es propiedad de este
                    // bucle. El finally externo garantiza su liberación incluso si la
                    // cancelación llega antes de empezar a reproducirlo.
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                        // Una pausa que cierra la compuerta inmediatamente
                        // después de la espera anterior no debe iniciar el
                        // fragmento: la compuerta es la fuente de verdad (se
                        // cierra antes de publicar Paused y se abre tras
                        // reanudar la salida), así que basta reesperar a ella.
                        while (_pauseGate.IsClosed)
                        {
                            await _pauseGate.WaitAsync(ct).ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                        }

                        _prefetch.OnFragmentConsumed();

                        var now = DateTimeOffset.UtcNow;
                        if (first)
                        {
                            first = false;
                            _metrics.RecordFirstFragment(_metrics.SessionElapsed);
                        }
                        else if (previousEnd is not null)
                        {
                            _metrics.RecordInterFragmentGap(now - previousEnd.Value);
                        }

                        _cursor.MoveTo(fragment.Segment);
                        Log(DiagnosticLevel.Debug, generation,
                            $"Fragmento {fragment.Segment.FragmentIndex + 1} de {_cursor.Take().Total}.");

                        // Una pausa que aterriza entre la espera de la compuerta y
                        // este punto no debe publicar Playing: la comprobación y la
                        // transición son atómicas (antes se leía el estado y se
                        // publicaba a ciegas, invirtiendo la pausa).
                        if (_states.TryMarkPlaying(generation))
                            RaiseStatus(PlaybackState.Playing);

                        var clock = Stopwatch.StartNew();
                        try
                        {
                            await _output.PlayAsync(fragment.Audio, ct).ConfigureAwait(false);
                            // Solo un fragmento reproducido correctamente cuenta como
                            // reproducido; un fallo no debe inflar el progreso ni métricas.
                            Interlocked.Increment(ref _played);
                            _metrics.RecordPlayed();
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _playbackFailed = true;
                            ReportError(new SpeechError(_engine.Id,
                                $"Error al reproducir el fragmento {fragment.Segment.FragmentIndex + 1}: {UserFacingErrors.Describe(ex)}",
                                true, ex));
                        }
                        finally
                        {
                            clock.Stop();
                            previousEnd = DateTimeOffset.UtcNow;
                            _prefetch.RecordPlayback(clock.Elapsed);

                            _metrics.RecordPlayback(clock.Elapsed, channel.Reader.Count + 1);
                        }
                    }
                    finally
                    {
                        await SafeDisposeAsync(fragment.Audio).ConfigureAwait(false);
                    }
                }

                // Cola vacía y el productor aún no ha terminado: hay una espera
                // real de síntesis. Se publica Buffering aquí (tras drenar la
                // cola), que es donde la condición puede cumplirse; comprobarla
                // tras WaitToReadAsync exigiría Count==0 con un elemento listo.
                if (!_producerCompleted && _states.StateOf(generation) == PlaybackState.Playing &&
                    _states.TryTransition(generation, PlaybackState.Buffering))
                {
                    RaiseStatus(PlaybackState.Buffering);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    /// <summary>
    /// Libera un búfer sin que su fallo aborte el pipeline: el fragmento ya se
    /// reprodujo (o se descartó por cancelación), así que un dispose que lanza
    /// solo se reporta, nunca sustituye al resultado ni pierde el resto.
    /// </summary>
    private async Task SafeDisposeAsync(Stream audio)
    {
        try { await audio.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id,
                "No se pudo liberar el búfer de un fragmento.", true, ex));
        }
    }

    /// <summary>Libera los streams pregenerados que no llegaron a reproducirse.</summary>
    private async Task DrainAsync(ChannelReader<PreparedFragment> reader)
    {
        while (reader.TryRead(out var fragment))
        {
            try { await fragment.Audio.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Un stream que no se libera no debe impedir liberar los demás
                // ni la limpieza de la sesión en el finally del pipeline, pero
                // tampoco desaparecer en silencio: se reporta como recuperable.
                ReportError(new SpeechError(_engine.Id,
                    "No se pudo liberar el búfer de un fragmento.", true, ex));
            }
        }
    }

    private (TimeSpan Position, TimeSpan Duration) OutputPosition(PlaybackState state)
    {
        if (state is PlaybackState.Playing or PlaybackState.Paused)
            return (SafeOutputPosition(), SafeOutputDuration());
        return (TimeSpan.Zero, TimeSpan.Zero);
    }

    private TimeSpan SafeOutputPosition()
    {
        try { return _output.Position; }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
    }

    private TimeSpan SafeOutputDuration()
    {
        try { return _output.Duration; }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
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

    private void Fail(long generation, string message, Exception? exception = null)
    {
        ReportError(new SpeechError(_engine.Id, message, false, exception));
        if (_states.TryTransition(generation, PlaybackState.Error))
            RaiseStatus(PlaybackState.Error, message: message);
    }

    /// <summary>
    /// Diagnóstico estructurado de una sesión: la generación identifica y
    /// correlaciona la operación y el texto del usuario nunca se registra.
    /// </summary>
    private void Log(DiagnosticLevel level, long generation, string message, Exception? exception = null) =>
        Safe(() => _diagnostics.Log(level, nameof(SpeechPlaybackEngine),
            $"[sesión {generation}] {message}", exception));

    /// <summary>Embudo de errores del motor: avisa a la UI y deja rastro de diagnóstico.</summary>
    private void ReportError(SpeechError error)
    {
        Safe(() => ErrorOccurred?.Invoke(this, error));
        Log(error.IsRecoverable ? DiagnosticLevel.Warning : DiagnosticLevel.Error,
            Interlocked.Read(ref _generation), $"{error.EngineId}: {error.Message}", error.Exception);
    }

    /// <summary>
    /// Publica una instantánea coherente del cursor. El texto puede sobrescribirse
    /// (por ejemplo, al detenerse); el resto de campos se leen de una sola vez.
    /// </summary>
    private void RaiseStatus(PlaybackState state, string? text = null, string? message = null)
    {
        var cursor = _cursor.Take();
        var (pos, dur) = state == PlaybackState.Paused
            ? _cursor.PausedPosition()
            : OutputPosition(state);
        Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, cursor.Current, cursor.Total,
            PlaybackProgress.Fraction(cursor.Current, cursor.Total), text ?? cursor.Text, message, pos, dur,
            Interlocked.Read(ref _generation), cursor.ParagraphIndex, cursor.TotalParagraphs,
            cursor.StartIndex, cursor.Length)));
    }

    /// <summary>Un suscriptor que lanza no debe romper la máquina de estados ni el worker.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el motor */ }
    }

    private sealed record PreparedFragment(TextSegment Segment, Stream Audio);

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        // En el cierre no se puede abandonar al worker: la raíz de composición
        // libera la salida y el sintetizador justo después y podría seguirlos
        // usando. Si la parada lo dejó en cuarentena, se espera aquí sin plazo
        // (el proceso está terminando).
        Task? abandoned;
        lock (_sync)
            abandoned = _abandonedWorker;
        if (abandoned is not null)
        {
            try { await abandoned.ConfigureAwait(false); }
            catch { /* el pipeline ya reportó el fallo */ }
        }

        Log(DiagnosticLevel.Debug, Interlocked.Read(ref _generation), "Motor liberado.");

        // El motor de voz y la salida de audio se inyectan: pertenecen al composition
        // root que los creó (el contenedor de MAUI o Program en la CLI) y ese único
        // dueño es quien los libera. Liberarlos aquí los dejaría doblemente liberados
        // cuando el contenedor cierre sus singletons.
        _sessionGate.Dispose();
    }
}
