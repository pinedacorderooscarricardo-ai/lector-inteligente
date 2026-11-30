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
    private readonly object _metricsSync = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PlaybackStateMachine _states = new();
    private readonly AdaptivePrefetchController _prefetch = new(2, 1, 8);

    private CancellationTokenSource? _lifetime;
    private TaskCompletionSource? _resumeSignal;
    private Task? _worker;
    private IReadOnlyList<TextSegment> _segments = Array.Empty<TextSegment>();
    private int _currentFragment;
    private int _totalFragments;
    private string _currentText = string.Empty;
    private TimeSpan _pausedPosition;
    private TimeSpan _pausedDuration;
    private long _generation;
    private volatile bool _producerCompleted;
    private int _played;
    private bool _playbackFailed;
    private PlaybackMetrics _metrics = new();
    private WavFormatInfo? _firstFormat;
    private Stopwatch? _sessionClock;
    private TimeSpan _interFragmentSum;
    private TimeSpan _maxInterFragmentGap;
    private int _interFragmentCount;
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

    public PlaybackMetrics CurrentMetrics
    {
        get { lock (_metricsSync) return _metrics.Snapshot(); }
    }

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            var (position, duration) = OutputPosition(state);
            lock (_sync)
            {
                return new PlaybackStatus(state, _currentFragment, _totalFragments,
                    Fraction(), _currentText, null, position, duration);
            }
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

            var segments = _segmenter.Segment(request.SpokenText, request.MaxFragmentLength);
            if (segments.Count == 0)
            {
                _states.TryTransition(_states.Generation, PlaybackState.Idle);
                RaiseStatus(PlaybackState.Idle, string.Empty, 0, 0);
                return;
            }

            if (!_states.TryBegin(out var generation))
                throw new InvalidOperationException("Ya hay una reproducción activa.");

            RaiseStatus(PlaybackState.Initializing, segments[0].Text, 0, segments.Count);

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
                _resumeSignal = null;
                _segments = segments;
                _currentFragment = 0;
                _totalFragments = segments.Count;
                _currentText = segments[0].Text;
                _pausedPosition = TimeSpan.Zero;
                _pausedDuration = TimeSpan.Zero;
                _producerCompleted = false;
                _played = 0;
                _playbackFailed = false;
                _firstFormat = null;
                _sessionClock = Stopwatch.StartNew();
                _interFragmentSum = TimeSpan.Zero;
                _maxInterFragmentGap = TimeSpan.Zero;
                _interFragmentCount = 0;
            }
            _prefetch.Reset();
            lock (_metricsSync)
            {
                _metrics = new PlaybackMetrics
                {
                    Generation = generation,
                    StartedAt = DateTimeOffset.UtcNow,
                    TotalFragments = segments.Count,
                    AdaptivePrefetchTarget = _prefetch.Target
                };
            }

            _states.TryTransition(generation, PlaybackState.Preparing);
            RaiseStatus(PlaybackState.Preparing, segments[0].Text, 0, segments.Count);

            try
            {
                _engine.SetRate(request.Rate);
                _engine.SetVolume(request.Volume);
                _engine.SetPitch(request.Pitch);

                _worker = RunPipelineAsync(channel, generation, request, lifetime.Token);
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
        TimeSpan position;
        TimeSpan duration;
        lock (_sync)
        {
            if (!PlaybackStateMachine.CanPause(_states.State))
                return;

            // Cierra cualquier espera anterior y abre una nueva compuerta compartida
            // por productor y consumidor: ni se sintetiza ni se inicia audio en pausa.
            _resumeSignal?.TrySetResult();
            _resumeSignal = NewTcs();
        }

        // Leer la posición/duración de la salida puede bloquear o lanzar: se hace
        // fuera del lock para no retenerlo mientras se consulta el dispositivo.
        position = SafeOutputPosition();
        duration = SafeOutputDuration();
        lock (_sync)
        {
            _pausedPosition = position;
            _pausedDuration = duration;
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
            ReleasePauseGate();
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
            ReleasePauseGate();
            return;
        }

        var generation = _generation;
        if (_states.TryTransition(generation, PlaybackState.Paused))
            RaiseStatus(PlaybackState.Paused, _currentText, _currentFragment, _totalFragments, position, duration);
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_states.State != PlaybackState.Paused)
                return;
        }

        // Solo se abre la compuerta si la reanudación llegó a buen fin o si el
        // token del llamador la canceló: en ese caso nadie va a reintentar y el
        // pipeline debe poder avanzar hacia un estado terminal. Un fallo real de
        // la salida conserva la pausa (y la compuerta) para permitir reintentar.
        var releaseGate = false;
        try
        {
            await _output.ResumeAsync(ct).ConfigureAwait(false);
            releaseGate = true;
        }
        catch (OperationCanceledException)
        {
            releaseGate = true;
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
            if (releaseGate)
                ReleasePauseGate();
        }

        var generation = _generation;
        if (_states.TryTransition(generation, PlaybackState.Playing))
        {
            var (position, duration) = OutputPosition(PlaybackState.Playing);
            RaiseStatus(PlaybackState.Playing, _currentText, _currentFragment, _totalFragments, position, duration);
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

        var lifetime = _lifetime;
        _lifetime = null;
        lifetime?.Cancel();

        ReleasePauseGate();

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

        var worker = _worker;
        _worker = null;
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

        lifetime?.Dispose();
        _prefetch.Reset();

        lock (_metricsSync)
        {
            _metrics.StopResponseTime = sw.Elapsed;
            _metrics.AdaptivePrefetchTarget = _prefetch.Target;
        }

        if (wasActive && _states.TryTransition(generation, PlaybackState.Stopped))
            RaiseStatus(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
    }

    private async Task RunPipelineAsync(Channel<PreparedFragment> channel, long generation,
        PlaybackRequest request, CancellationToken ct)
    {
        var producer = ProduceAsync(channel, generation, request, ct);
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
                RaiseStatus(PlaybackState.Buffering, _currentText, 0, _totalFragments);

            await Task.WhenAll(producer, consumer).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _states.StateOf(generation) == PlaybackState.Stopping)
                return;

            var played = Volatile.Read(ref _played);
            var pending = channel.Reader.Count;
            if (_playbackFailed)
            {
                Fail(generation, "La reproducción terminó con errores de salida.");
            }
            else if (played == _totalFragments && pending == 0)
            {
                // Una pausa diferida sobre el último fragmento deja el estado en
                // Paused: se cierra la pausa antes de publicar la finalización.
                if (_states.StateOf(generation) == PlaybackState.Paused)
                    _states.TryTransition(generation, PlaybackState.Playing);

                // Completed solo si no queda audio en la cola y se reproducen todos.
                if (_states.TryTransition(generation, PlaybackState.Completed))
                    RaiseStatus(PlaybackState.Completed, string.Empty, _totalFragments - 1, _totalFragments);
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
                    RaiseStatus(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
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
                _worker = null;
                var lifetime = _lifetime;
                _lifetime = null;
                lifetime?.Dispose();
            }

            lock (_metricsSync)
            {
                _metrics.AdaptivePrefetchTarget = _prefetch.Target;
                _metrics.MaxInterFragmentGap = _maxInterFragmentGap;
                _metrics.AverageInterFragmentGap = _interFragmentCount == 0
                    ? TimeSpan.Zero
                    : TimeSpan.FromTicks(_interFragmentSum.Ticks / _interFragmentCount);
            }
        }
    }

    private async Task ProduceAsync(Channel<PreparedFragment> channel, long generation,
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
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);

                // Límite adaptativo: como máximo 'target' fragmentos preparados.
                await _prefetch.WaitForCapacityAsync(() => channel.Reader.Count, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                var segment = segments[i];
                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                var clock = Stopwatch.StartNew();
                var audio = await _synthesisRetry.SynthesizeAsync(spoken, i, generation, ct).ConfigureAwait(false);
                clock.Stop();
                _prefetch.RecordSynthesis(clock.Elapsed);

                lock (_metricsSync)
                {
                    _metrics.TotalSynthesisTime += clock.Elapsed;
                    _metrics.SynthesizedFragments++;
                    _metrics.AdaptivePrefetchTarget = _prefetch.Target;
                }

                if (audio is null)
                {
                    lock (_metricsSync) _metrics.SkippedFragments++;
                    continue;
                }

                try
                {
                    if (WavFormatInspector.TryRead(audio, out var format))
                    {
                        WavFormatInfo first;
                        lock (_sync)
                        {
                            _firstFormat ??= format;
                            first = _firstFormat.Value;
                        }
                        if (first != format)
                        {
                            lock (_metricsSync) _metrics.FormatMismatches++;
                            if (!mismatchReported)
                            {
                                mismatchReported = true;
                                Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                                    "Los fragmentos no comparten el mismo formato WAV; cada uno se reproduce de forma independiente.",
                                    true)));
                            }
                        }
                    }

                    await channel.Writer.WriteAsync(new PreparedFragment(segment, audio), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Incluye cancelación, cierre del canal y fallo al inspeccionar:
                    // ningún stream creado puede quedar abandonado.
                    await audio.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                lock (_metricsSync)
                    _metrics.PrefetchPeak = Math.Max(_metrics.PrefetchPeak, channel.Reader.Count);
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
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);

                if (channel.Reader.Count == 0 && !_producerCompleted &&
                    _states.StateOf(generation) == PlaybackState.Playing &&
                    _states.TryTransition(generation, PlaybackState.Buffering))
                {
                    RaiseStatus(PlaybackState.Buffering, _currentText, _currentFragment, _totalFragments);
                }

                while (channel.Reader.TryRead(out var fragment))
                {
                    // Desde que se retira de la cola, el stream es propiedad de este
                    // bucle. El finally externo garantiza su liberación incluso si la
                    // cancelación llega antes de empezar a reproducirlo.
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitWhilePausedAsync(ct).ConfigureAwait(false);

                        _prefetch.OnFragmentConsumed();

                        var now = DateTimeOffset.UtcNow;
                        if (first)
                        {
                            first = false;
                            lock (_metricsSync)
                            {
                                if (_metrics.TimeToFirstFragment == TimeSpan.Zero && _sessionClock is not null)
                                    _metrics.TimeToFirstFragment = _sessionClock.Elapsed;
                            }
                        }
                        else if (previousEnd is not null)
                        {
                            var gap = now - previousEnd.Value;
                            if (gap < TimeSpan.Zero) gap = TimeSpan.Zero;
                            _interFragmentSum += gap;
                            _interFragmentCount++;
                            if (gap > _maxInterFragmentGap)
                                _maxInterFragmentGap = gap;
                        }

                        lock (_sync)
                        {
                            _currentFragment = fragment.Segment.FragmentIndex;
                            _currentText = fragment.Segment.Text;
                        }

                        if (_states.StateOf(generation) != PlaybackState.Playing)
                            _states.TryTransition(generation, PlaybackState.Playing);

                        RaiseStatus(PlaybackState.Playing, fragment.Segment.Text,
                            fragment.Segment.FragmentIndex, fragment.Segment.FragmentCount);

                        var clock = Stopwatch.StartNew();
                        try
                        {
                            await _output.PlayAsync(fragment.Audio, ct).ConfigureAwait(false);
                            // Solo un fragmento reproducido correctamente cuenta como
                            // reproducido; un fallo no debe inflar el progreso ni métricas.
                            Interlocked.Increment(ref _played);
                            lock (_metricsSync)
                                _metrics.PlayedFragments++;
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

                            lock (_metricsSync)
                            {
                                _metrics.TotalPlaybackTime += clock.Elapsed;
                                _metrics.ActiveAudioStreamsPeak = Math.Max(
                                    _metrics.ActiveAudioStreamsPeak, channel.Reader.Count + 1);
                            }
                        }
                    }
                    finally
                    {
                        await fragment.Audio.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    /// <summary>Abre la compuerta compartida por productor y consumidor, si está cerrada.</summary>
    private void ReleasePauseGate()
    {
        lock (_sync)
        {
            _resumeSignal?.TrySetResult();
            _resumeSignal = null;
        }
    }

    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        while (true)
        {
            TaskCompletionSource? signal;
            lock (_sync) signal = _resumeSignal;
            if (signal is null || signal.Task.IsCompleted)
                return;
            await signal.Task.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Libera los streams pregenerados que no llegaron a reproducirse.</summary>
    private static async Task DrainAsync(ChannelReader<PreparedFragment> reader)
    {
        while (reader.TryRead(out var fragment))
        {
            try { await fragment.Audio.DisposeAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { /* ya liberado por otra vía */ }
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

    private double Fraction() =>
        _totalFragments == 0 ? 0 : Math.Min(1.0, (double)(_currentFragment + 1) / _totalFragments);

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

    private void Fail(long generation, string message, Exception? exception = null)
    {
        Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, message, false, exception)));
        if (_states.TryTransition(generation, PlaybackState.Error))
            RaiseStatus(PlaybackState.Error, _currentText, _currentFragment, _totalFragments, null, null, message);
    }

    private void RaiseStatus(PlaybackState state, string text, int current, int total,
        TimeSpan? position = null, TimeSpan? duration = null, string? message = null)
    {
        var pos = position ?? (state is PlaybackState.Paused ? _pausedPosition : TimeSpan.Zero);
        var dur = duration ?? (state is PlaybackState.Paused ? _pausedDuration : TimeSpan.Zero);
        Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
            total == 0 ? 0 : Math.Min(1.0, (double)(current + 1) / total), text, message, pos, dur)));
    }

    /// <summary>Un suscriptor que lanza no debe romper la máquina de estados ni el worker.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el motor */ }
    }

    private static TaskCompletionSource NewTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record PreparedFragment(TextSegment Segment, Stream Audio);

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _engine.DisposeAsync().ConfigureAwait(false);
        await _output.DisposeAsync().ConfigureAwait(false);
        _sessionGate.Dispose();
    }
}
