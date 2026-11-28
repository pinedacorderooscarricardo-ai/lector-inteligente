using Lector.Core.Abstractions;
using Lector.Shared.Enums;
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

    private CancellationTokenSource? _lifetime;
    private TaskCompletionSource? _resumeSignal;
    private Task? _worker;
    private PlaybackState _state = PlaybackState.Idle;
    private string _currentText = string.Empty;
    private int _currentFragment;
    private int _totalFragments;

    public DirectSpeechPlaybackEngine(ISpeechEngine engine, ITextSegmenter? segmenter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _segmenter = segmenter ?? new LinguisticSegmenter();
    }

    public PlaybackState State
    {
        get { lock (_sync) return _state; }
    }

    public PlaybackStatus CurrentStatus
    {
        get
        {
            lock (_sync)
            {
                return new PlaybackStatus(_state, _currentFragment, _totalFragments,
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

        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        var segments = _segmenter.Segment(request.SpokenText, request.MaxFragmentLength);
        if (segments.Count == 0)
            return;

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

        SetState(PlaybackState.Preparing, segments[0].Text, 0, segments.Count);
        // El motor de SAPI (y cualquier motor síncrono) puede bloquear al llamador
        // dentro de RunAsync; el worker se lanza en el pool para que PlayAsync
        // nunca se quede esperando a que termine la lectura.
        _worker = Task.Run(() => RunAsync(segments, request, lifetime.Token));
    }

    private async Task RunAsync(IReadOnlyList<TextSegment> segments, PlaybackRequest request, CancellationToken ct)
    {
        try
        {
            var failed = false;
            for (var i = 0; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);

                var segment = segments[i];
                SetState(PlaybackState.Playing, segment.Text, i, segments.Count);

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
                            $"Error al reproducir el fragmento {i + 1}: {ex.Message}", retries < 2, ex)));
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

            if (ct.IsCancellationRequested)
                return;

            if (failed)
                SetState(PlaybackState.Failed, _currentText, _currentFragment, _totalFragments);
            else
                SetState(PlaybackState.Completed, string.Empty, _currentFragment, _totalFragments);
        }
        catch (OperationCanceledException)
        {
            SetState(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
        }
        catch (Exception ex)
        {
            Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, ex.Message, false, ex)));
            SetState(PlaybackState.Failed, _currentText, _currentFragment, _totalFragments);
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
        lock (_sync)
        {
            if (_state is not (PlaybackState.Playing or PlaybackState.Preparing))
                return Task.CompletedTask;
            _resumeSignal?.TrySetResult();
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        SetState(PlaybackState.Paused, _currentText, _currentFragment, _totalFragments);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_state != PlaybackState.Paused)
                return Task.CompletedTask;
            _resumeSignal?.TrySetResult();
            _resumeSignal = null;
        }
        SetState(PlaybackState.Playing, _currentText, _currentFragment, _totalFragments);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _stopGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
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
                    Safe(() => ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, ex.Message, false, ex)));
                }
            }

            lifetime?.Dispose();
            SetState(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
        }
        finally
        {
            _stopGate.Release();
        }
    }

    private void SetState(PlaybackState state, string text, int current, int total)
    {
        lock (_sync)
        {
            _state = state;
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
    }
}
