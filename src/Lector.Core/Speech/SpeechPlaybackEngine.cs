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
    private readonly object _sync = new();
    private readonly PlaybackCursor _cursor = new();
    private readonly PlaybackMetricsRecorder _metrics = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PlaybackStateMachine _states = new();
    private readonly AdaptivePrefetchController _prefetch = new(2, 1, 8);
    private readonly PauseGate _pauseGate = new();

    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private IReadOnlyList<TextSegment> _segments = Array.Empty<TextSegment>();
    private long _generation;
    private volatile bool _producerCompleted;
    private int _played;
    private bool _playbackFailed;
    private readonly SynthesisRetry _synthesisRetry;

    public SpeechPlaybackEngine(ISpeechEngine engine, IAudioOutput output, ITextSegmenter? segmenter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _segmenter = segmenter ?? new LinguisticSegmenter();
        _synthesisRetry = new SynthesisRetry(_engine, MaxSynthesisRetries,
            error => Safe(() => ErrorOccurred?.Invoke(this, error)));
    }

    public PlaybackState State => _states.State;

    public PlaybackMetrics CurrentMetrics => _metrics.Snapshot();

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            var (position, duration) = OutputPosition(state);
            var cursor = _cursor.Snapshot();
            return new PlaybackStatus(state, cursor.Current, cursor.Total,
                PlaybackProgress.Fraction(cursor.Current, cursor.Total),
                cursor.Text, null, position, duration);
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Cierra por completo cualquier sesión anterior antes de crear recursos
            // nuevos. Así ningún fragmento antiguo puede sonar en la lectura nueva.
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);

            // Límite efectivo: el menor entre lo pedido y lo que el proveedor
            // declara aceptar. La segmentación nunca parte una palabra salvo
            // que supere ese límite (ver LinguisticSegmenter).
            var effectiveMaxLength = request.MaxFragmentLength;
            if (_engine.MaxUtteranceLength is var engineMax and > 0)
                effectiveMaxLength = Math.Min(effectiveMaxLength, engineMax);

            var segments = _segmenter.Segment(request.SpokenText, effectiveMaxLength);

            // Validar una vez, antes de abrir la sesión: un Rate/Volume/Pitch
            // inválido debe fallar aquí, no a mitad del productor tras empezar
            // a sonar fragmentos anteriores. (Con el texto ya segmentado: el
            // texto vacío conserva su salida Idle de abajo sin lanzar.)
            if (segments.Count > 0)
                new SpeechRequest(segments[0].Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

            if (segments.Count == 0)
            {
                _states.TryTransition(_states.Generation, PlaybackState.Idle);
                _cursor.Reset(0, string.Empty);
                RaiseStatus(PlaybackState.Idle, string.Empty);
                return;
            }

            if (!_states.TryBegin(out var generation))
                throw new InvalidOperationException("Ya hay una reproducción activa.");

            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var capacity = Math.Clamp(request.PrefetchFragments, 1, 8) + 1;
            var channel = Channel.CreateBounded<PreparedFragment>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });

            lock (_sync)
            {
                _generation = generation;
                _lifetime = lifetime;
                _segments = segments;
                _producerCompleted = false;
                _played = 0;
                _playbackFailed = false;
            }
            // La petición siembra el objetivo adaptativo: antes se ignoraba y
            // siempre se arrancaba en 2 aunque el llamador pidiera otro valor.
            _prefetch.Reset(Math.Clamp(request.PrefetchFragments, 1, 8));
            _pauseGate.Open();
            _cursor.Reset(segments.Count, segments[0].Text);
            _metrics.StartSession(generation, segments.Count, _prefetch.Target);

            RaiseStatus(PlaybackState.Initializing);
            _states.TryTransition(generation, PlaybackState.Preparing);
            RaiseStatus(PlaybackState.Preparing);

            try
            {
                _engine.SetRate(request.Rate);
                _engine.SetVolume(request.Volume);
                _engine.SetPitch(request.Pitch);

                var worker = RunPipelineAsync(channel, generation, request, lifetime.Token);
                lock (_sync) _worker = worker;
            }
            catch (Exception ex)
            {
                // Si la configuración falla, nadie llega a poseer el CTS ni el worker:
                // cancelarlo y liberarlo aquí evita fugas y un estado Preparing colgado.
                lifetime.Cancel();
                lifetime.Dispose();
                lock (_sync)
                {
                    if (ReferenceEquals(_lifetime, lifetime)) _lifetime = null;
                }
                Fail(generation, "No se pudo configurar la reproducción.", ex);
                throw;
            }
        }
        finally
        {
            _sessionGate.Release();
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
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "No se pudo pausar la salida de audio.", true, ex)));
        }

        if (!paused)
        {
            // La salida sigue sonando: se reabre la compuerta para no bloquear el
            // pipeline y no se declara una pausa que no existe.
            _pauseGate.OpenIfCurrent(gateVersion);
            return;
        }

        if (_states.TryTransition(generation, PlaybackState.Paused))
            RaiseStatus(PlaybackState.Paused);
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
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "No se pudo reanudar la salida de audio.", true, ex)));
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
            RaiseStatus(PlaybackState.Playing);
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

        // El worker puede liberar el CTS al terminar su sesión: el intercambio
        // atómico evita quedarse con una instancia ya liberada y la cancelación
        // tolera la carrera restante entre el intercambio y la liberación.
        var lifetime = Interlocked.Exchange(ref _lifetime, null);
        try { lifetime?.Cancel(); }
        catch (ObjectDisposedException) { /* la sesión ya terminó y liberó su CTS */ }

        _pauseGate.Open();

        // La síntesis pendiente se cancela en el motor nativo, no solo en el token:
        // Android y Windows pueden seguir escribiendo audio después de cancelar.
        try
        {
            _engine.Stop();
        }
        catch (Exception ex)
        {
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex)));
        }

        try
        {
            await _output.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "Error al detener la salida de audio.", true, ex)));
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
                Safe(() => ErrorOccurred?.Invoke(this,
                    new SpeechError(_engine.Id, UserFacingErrors.Describe(ex), false, ex)));
            }
        }

        // El motor vive toda la sesión de app: no retener los textos de la
        // última lectura hasta el próximo Play.
        lock (_sync)
        {
            _segments = Array.Empty<TextSegment>();
        }

        lifetime?.Dispose();
        _prefetch.Reset();
        _metrics.RecordStopResponse(sw.Elapsed, _prefetch.Target);

        if (wasActive && _states.TryTransition(generation, PlaybackState.Stopped))
            RaiseStatus(PlaybackState.Stopped, string.Empty);
    }

    private async Task RunPipelineAsync(Channel<PreparedFragment> channel, long generation,
        PlaybackRequest request, CancellationToken ct)
    {
        var producer = ProduceAsync(channel, request, ct);
        var consumer = ConsumeAsync(channel, generation, ct);
        var sessionLifetime = _lifetime;

        // Si una mitad falla, la otra debe enterarse: un productor muerto deja
        // al consumidor esperando para siempre y viceversa.
        _ = producer.ContinueWith(t =>
        {
            if (t.IsFaulted)
                channel.Writer.TryComplete(t.Exception);
        }, TaskScheduler.Default);
        _ = consumer.ContinueWith(t =>
        {
            if (!t.IsFaulted || generation != Interlocked.Read(ref _generation))
                return;
            try
            {
                sessionLifetime?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // La sesión ya terminó y liberó su CTS: no hay nada que cancelar.
            }
        }, TaskScheduler.Default);

        try
        {
            if (_states.TryTransition(generation, PlaybackState.Buffering))
                RaiseStatus(PlaybackState.Buffering);

            await Task.WhenAll(producer, consumer).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _states.StateOf(generation) == PlaybackState.Stopping)
            {
                FinishCanceledPipeline(_states, generation,
                    state => RaiseStatus(state, string.Empty));
                return;
            }

            var played = Volatile.Read(ref _played);
            var pending = channel.Reader.Count;
            var total = _cursor.Snapshot().Total;
            if (_playbackFailed)
            {
                Fail(generation, "La reproducción terminó con errores de salida.");
            }
            else if (played == total && pending == 0)
            {
                // Completed solo si no queda audio en la cola y se reproducen todos.
                // TryFinish es atómico desde Paused: el puente en dos pasos
                // (Paused→Playing→Completed) perdía el estado terminal si la
                // pausa aterrizaba entre ambas transiciones.
                if (_states.TryFinish(generation, PlaybackState.Completed))
                    RaiseStatus(PlaybackState.Completed, string.Empty);
            }
            else
            {
                Fail(generation, "La reproducción terminó con fragmentos pendientes.");
            }
        }
        catch (OperationCanceledException)
        {
            await CleanupAbortedSessionAsync().ConfigureAwait(false);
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

            if (generation == Interlocked.Read(ref _generation))
            {
                lock (_sync) _worker = null;
                // Intercambio atómico: StopCoreAsync puede estar leyendo el CTS
                // en paralelo y no debe quedarse con una instancia ya liberada.
                Interlocked.Exchange(ref _lifetime, null)?.Dispose();
            }

            _metrics.CompleteSession(_prefetch.Target);
        }
    }

    private async Task ProduceAsync(Channel<PreparedFragment> channel,
        PlaybackRequest request, CancellationToken ct)
    {
        var mismatchReported = false;
        try
        {
            IReadOnlyList<TextSegment> segments;
            lock (_sync) segments = _segments;

            for (var i = 0; i < segments.Count; i++)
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
                            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                                $"No se pudo inspeccionar el formato de un fragmento: {UserFacingErrors.Describe(ex)}",
                                true, ex)));
                        }
                    }

                    if (inspected &&
                        _metrics.TryAcceptFormat(format))
                    {
                        _metrics.RecordFormatMismatch();
                        if (!mismatchReported)
                        {
                            mismatchReported = true;
                            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                                "Los fragmentos no comparten el mismo formato WAV; cada uno se reproduce de forma independiente.",
                                true)));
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

                        _cursor.MoveTo(fragment.Segment.FragmentIndex, fragment.Segment.Text);

                        // Defensa en profundidad frente a la ventana anterior: si
                        // la pausa aterrizó tras la revalidación, no se invierte
                        // el estado a Playing (la espera de arriba ya impide
                        // iniciar el fragmento mientras siga pausado).
                        var stateBeforePlay = _states.StateOf(generation);
                        if (stateBeforePlay != PlaybackState.Paused)
                        {
                            if (stateBeforePlay != PlaybackState.Playing)
                                _states.TryTransition(generation, PlaybackState.Playing);

                            RaiseStatus(PlaybackState.Playing);
                        }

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
                            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                                $"Error al reproducir el fragmento {fragment.Segment.FragmentIndex + 1}: {UserFacingErrors.Describe(ex)}",
                                true, ex)));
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
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                "No se pudo liberar el búfer de un fragmento.", true, ex)));
        }
    }

    /// <summary>Libera los streams pregenerados que no llegaron a reproducirse.</summary>
    private static async Task DrainAsync(ChannelReader<PreparedFragment> reader)
    {
        while (reader.TryRead(out var fragment))
        {
            try { await fragment.Audio.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Un stream que no se libera no debe impedir liberar los demás
                // ni la limpieza de la sesión en el finally del pipeline.
                Debug.WriteLine($"DrainAsync: {ex.GetType().Name}: {ex.Message}");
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
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex)));
        }

        try { await _output.StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "Error al detener la salida de audio.", true, ex)));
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
        Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, message, false, exception)));
        if (_states.TryTransition(generation, PlaybackState.Error))
            RaiseStatus(PlaybackState.Error, message: message);
    }

    /// <summary>
    /// Publica una instantánea coherente del cursor. El texto puede sobrescribirse
    /// (por ejemplo, al detenerse); el resto de campos se leen de una sola vez.
    /// </summary>
    private void RaiseStatus(PlaybackState state, string? text = null, string? message = null)
    {
        var (current, total, currentText) = _cursor.Snapshot();
        var (pos, dur) = state == PlaybackState.Paused
            ? _cursor.PausedPosition()
            : OutputPosition(state);
        Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
            PlaybackProgress.Fraction(current, total), text ?? currentText, message, pos, dur)));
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

        // El motor de voz y la salida de audio se inyectan: pertenecen al composition
        // root que los creó (el contenedor de MAUI o Program en la CLI) y ese único
        // dueño es quien los libera. Liberarlos aquí los dejaría doblemente liberados
        // cuando el contenedor cierre sus singletons.
        _sessionGate.Dispose();
    }
}
