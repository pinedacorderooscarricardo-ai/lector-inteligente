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
    // UNA compuerta para Play y Stop: con dos, un Stop externo podía colarse
    // entre el arranque de Play y la asignación del worker, no ver nada que
    // detener y dejar sonando una lectura que el usuario acababa de parar.
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PauseGate _pauseGate = new();
    // La misma máquina acotada por generación que usa el motor con búfer: evita
    // que un evento tardío (o un Resume concurrente con un Stop) publique Playing
    // después de Stopped/Failed.
    private readonly PlaybackStateMachine _states = new();

    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private long _pauseGateVersion;
    private int _disposed;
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
                    PlaybackProgress.Fraction(_currentFragment, _totalFragments),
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
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);

            var effectiveMaxLength = request.MaxFragmentLength;
            if (_engine.MaxUtteranceLength is var engineMax and > 0)
                effectiveMaxLength = Math.Min(effectiveMaxLength, engineMax);

            var segments = _segmenter.Segment(request.SpokenText, effectiveMaxLength);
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
                }
                Transition(currentGeneration, PlaybackState.Idle, string.Empty, 0, 0);
                return;
            }

            if (!_states.TryBegin(out var generation))
                throw new InvalidOperationException("Ya hay una reproducción activa.");

            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_sync)
            {
                _lifetime = lifetime;
                _currentFragment = 0;
                _totalFragments = segments.Count;
            }
            _pauseGate.Open();

            try
            {
                _engine.SetRate(request.Rate);
                _engine.SetVolume(request.Volume);
                _engine.SetPitch(request.Pitch);
            }
            catch (Exception ex)
            {
                // Mismo cierre que el motor con búfer: sin esto, un fallo de
                // configuración dejaba el CTS sin liberar y el estado atascado
                // en Initializing para siempre.
                lifetime.Cancel();
                lifetime.Dispose();
                lock (_sync)
                {
                    if (ReferenceEquals(_lifetime, lifetime)) _lifetime = null;
                }
                Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                    "No se pudo configurar la reproducción.", false, ex)));
                Transition(generation, PlaybackState.Failed, segments[0].Text, 0, segments.Count);
                throw;
            }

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
                if (_states.StateOf(generation) != PlaybackState.Paused)
                    Transition(generation, PlaybackState.Playing, segment.Text, i, segments.Count);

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
                    (attempt, ex) => Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                        $"Error al reproducir el fragmento {i + 1}: {UserFacingErrors.Describe(ex)}",
                        false, ex))),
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
            if (_states.TryFinish(generation, target))
                Publish(target, failed ? text : string.Empty, current, total);
            else
                Transition(generation, target, failed ? text : string.Empty, current, total);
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
        finally
        {
            // Al terminar (bien o mal) la sesión deja de ser dueña del worker y
            // del CTS: sin esto quedaban retenidos hasta el próximo Stop/Play.
            // Si StopCore ganó la carrera ya los retiró y esto no toca nada.
            CancellationTokenSource? lifetime = null;
            lock (_sync)
            {
                _worker = null;
                if (generation == _states.Generation)
                {
                    lifetime = _lifetime;
                    _lifetime = null;
                }
            }
            try { lifetime?.Dispose(); }
            catch (ObjectDisposedException) { /* StopCore ya lo liberó */ }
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

        var gateVersion = _pauseGate.Close();
        lock (_sync)
        {
            _pauseGateVersion = gateVersion;
        }

        // Un Stop concurrente puede ganar la carrera entre la comprobación y la
        // transición: en ese caso se deshace la compuerta y no se publica Paused.
        if (!_states.TryTransition(generation, PlaybackState.Paused))
        {
            _pauseGate.OpenIfCurrent(gateVersion);
            return Task.CompletedTask;
        }

        var (text, current, total) = Snapshot();
        Publish(PlaybackState.Paused, text, current, total);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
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
        Transition(generation, PlaybackState.Playing, text, current, total);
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

    /// <summary>Detiene la sesión actual. Debe llamarse con <see cref="_sessionGate"/> tomado.</summary>
    private async Task StopCoreAsync(CancellationToken ct)
    {
            var generation = _states.Generation;
            var wasActive = PlaybackStateMachine.IsActive(_states.StateOf(generation));
            if (wasActive)
                _states.TryBeginStop(generation);

            // Intercambio atómico como en el motor con búfer: el finally del
            // worker puede retirar y liberar el CTS en paralelo.
            var lifetime = Interlocked.Exchange(ref _lifetime, null);
            try { lifetime?.Cancel(); }
            catch (ObjectDisposedException) { /* el worker ya lo liberó */ }

            _pauseGate.Open();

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
            PlaybackProgress.Fraction(current, total), text)));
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

        // El motor inyectado pertenece al composition root (contenedor MAUI o CLI):
        // el reproductor solo libera lo que creó él mismo.
        _sessionGate.Dispose();
    }
}
