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
    private readonly object _sync = new();
    private readonly SemaphoreSlim _stopGate = new(1, 1);
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    // La misma máquina acotada por generación que usa el motor con búfer: evita
    // que un evento tardío (o un Resume concurrente con un Stop) publique Playing
    // después de Stopped/Failed.
    private readonly PlaybackStateMachine _states = new();

    private CancellationTokenSource? _lifetime;
    private TaskCompletionSource? _resumeSignal;
    private Task? _worker;
    private string _currentText = string.Empty;
    private int _currentFragment;
    private int _totalFragments;

    public DirectSpeechPlaybackEngine(ISpeechEngine engine, ITextSegmenter? segmenter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _segmenter = segmenter ?? new LinguisticSegmenter();
    }

    public PlaybackState State => _states.State;

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            lock (_sync)
            {
                return new PlaybackStatus(state, _currentFragment, _totalFragments,
                    _totalFragments == 0 ? 0 : Math.Min(1.0, (double)(_currentFragment + 1) / _totalFragments),
                    _currentText);
            }
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Sin este gate, dos llamadas concurrentes podían sobrescribir _lifetime y
        // _worker: el primer worker quedaba sin token cancelable ni referencia.
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);

            var segments = _segmenter.Segment(request.SpokenText, request.MaxFragmentLength);
            if (segments.Count == 0)
                return;

            if (!_states.TryBegin(out var generation))
                throw new InvalidOperationException("Ya hay una reproducción activa.");

            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_sync)
            {
                _lifetime = lifetime;
                _resumeSignal = null;
                _currentFragment = 0;
                _totalFragments = segments.Count;
            }

            _engine.SetRate(request.Rate);
            _engine.SetVolume(request.Volume);
            _engine.SetPitch(request.Pitch);

            Transition(generation, PlaybackState.Preparing, segments[0].Text, 0, segments.Count);
            // El motor de SAPI (y cualquier motor síncrono) puede bloquear al llamador
            // dentro de RunAsync; el worker se lanza en el pool para que PlayAsync
            // nunca se quede esperando a que termine la lectura.
            _worker = Task.Run(() => RunAsync(segments, request, lifetime.Token, generation));
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task RunAsync(IReadOnlyList<TextSegment> segments, PlaybackRequest request,
        CancellationToken ct, long generation)
    {
        try
        {
            var failed = false;
            for (var i = 0; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                var segment = segments[i];
                Transition(generation, PlaybackState.Playing, segment.Text, i, segments.Count);

                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                var retries = 0;
                var spokenOk = false;
                while (!spokenOk)
                {
                    try
                    {
                        await _engine.SpeakAsync(spoken, ct).ConfigureAwait(false);
                        spokenOk = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                            $"Error al reproducir el fragmento {i + 1}: {UserFacingErrors.Describe(ex)}", retries < 2, ex)));
                        if (retries++ >= 2) break;
                        await Task.Delay(50 * retries, ct).ConfigureAwait(false);
                    }
                }

                // Agotar los reintentos no puede presentarse como una lectura
                // terminada correctamente: se detiene aquí y se publica el fallo.
                if (!spokenOk)
                {
                    failed = true;
                    break;
                }
            }

            ct.ThrowIfCancellationRequested();

            var (text, current, total) = Snapshot();
            // Una pausa diferida sobre el último fragmento deja el estado en Paused:
            // se cierra antes de publicar el resultado para no perder la finalización.
            if (_states.StateOf(generation) == PlaybackState.Paused)
                _states.TryTransition(generation, PlaybackState.Playing);

            Transition(generation, failed ? PlaybackState.Failed : PlaybackState.Completed,
                failed ? text : string.Empty, current, total);
        }
        catch (OperationCanceledException)
        {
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
            Safe(() => ErrorOccurred?.Invoke(this,
                new SpeechError(_engine.Id, UserFacingErrors.Describe(ex), false, ex)));
            var (text, current, total) = Snapshot();
            Transition(generation, PlaybackState.Failed, text, current, total);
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

    /// <summary>
    /// Pausa diferida: marca el punto de parada y deja terminar el fragmento actual.
    /// No se llama a <c>ISpeechEngine.Stop()</c> para no destruirlo.
    /// </summary>
    public Task PauseAsync(CancellationToken ct = default)
    {
        var generation = _states.Generation;
        if (!PlaybackStateMachine.CanPause(_states.StateOf(generation)))
            return Task.CompletedTask;

        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _resumeSignal?.TrySetResult();
            _resumeSignal = signal;
        }

        // Un Stop concurrente puede ganar la carrera entre la comprobación y la
        // transición: en ese caso se deshace la compuerta y no se publica Paused.
        if (!_states.TryTransition(generation, PlaybackState.Paused))
        {
            lock (_sync)
            {
                signal.TrySetResult();
                if (ReferenceEquals(_resumeSignal, signal))
                    _resumeSignal = null;
            }
            return Task.CompletedTask;
        }

        var (text, current, total) = Snapshot();
        Publish(PlaybackState.Paused, text, current, total);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        var generation = _states.Generation;
        if (_states.StateOf(generation) != PlaybackState.Paused)
            return Task.CompletedTask;

        TaskCompletionSource? signal;
        lock (_sync)
        {
            signal = _resumeSignal;
            _resumeSignal = null;
        }
        signal?.TrySetResult();

        var (text, current, total) = Snapshot();
        // Si StopAsync ya pasó a Stopping, TryTransition rechaza Paused -> Playing
        // y no se publica el estado que aparentemente reanudó la lectura.
        Transition(generation, PlaybackState.Playing, text, current, total);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _stopGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var generation = _states.Generation;
            var wasActive = PlaybackStateMachine.IsActive(_states.StateOf(generation));
            if (wasActive)
                _states.TryBeginStop(generation);

            var lifetime = _lifetime;
            _lifetime = null;
            lifetime?.Cancel();

            lock (_sync)
            {
                _resumeSignal?.TrySetResult();
                _resumeSignal = null;
            }

            try { _engine.Stop(); }
            catch (Exception ex)
            {
                Safe(() => ErrorOccurred?.Invoke(this,
                    new SpeechError(_engine.Id, "Error al cancelar la síntesis.", true, ex)));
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
            if (wasActive)
            {
                var (_, current, total) = Snapshot();
                Transition(generation, PlaybackState.Stopped, string.Empty, current, total);
            }
        }
        finally
        {
            _stopGate.Release();
        }
    }

    private (string Text, int Current, int Total) Snapshot()
    {
        lock (_sync)
            return (_currentText, _currentFragment, _totalFragments);
    }

    /// <summary>Cambia de estado solo si la generación y la transición son válidas.</summary>
    private void Transition(long generation, PlaybackState state, string text, int current, int total)
    {
        if (!_states.TryTransition(generation, state))
            return;
        Publish(state, text, current, total);
    }

    private void Publish(PlaybackState state, string text, int current, int total)
    {
        lock (_sync)
        {
            _currentText = text;
            _currentFragment = current;
            _totalFragments = total;
        }
        Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
            total == 0 ? 0 : Math.Min(1.0, (double)(current + 1) / total), text)));
    }

    /// <summary>Un suscriptor que lanza no debe romper el worker ni la máquina de estados.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el reproductor */ }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _engine.DisposeAsync().ConfigureAwait(false);
        _stopGate.Dispose();
        _sessionGate.Dispose();
    }
}
