using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reproductor continuo basado en un único productor (síntesis) y un único consumidor
/// (salida de audio) comunicados por un canal acotado. Nunca compiten varios procesos
/// por el dispositivo, la pregeneración se limita con la capacidad del canal, los
/// streams se liberan siempre y la detención es totalmente asíncrona.
/// </summary>
public sealed class SpeechPlaybackEngine : ISpeechPlaybackEngine
{
    private const int MaxSynthesisRetries = 2;

    private readonly ISpeechEngine _engine;
    private readonly IAudioOutput _output;
    private readonly ITextSegmenter _segmenter;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _stopGate = new(1, 1);

    private CancellationTokenSource? _lifetime;
    private TaskCompletionSource? _resumeSignal;
    private Task? _worker;
    private ChannelReader<PreparedFragment>? _reader;
    private IReadOnlyList<TextSegment> _segments = Array.Empty<TextSegment>();
    private int _currentFragment;
    private PlaybackState _state = PlaybackState.Idle;
    private string _currentText = string.Empty;
    private int _totalFragments;
    private TimeSpan _pausedPosition;

    public SpeechPlaybackEngine(ISpeechEngine engine, IAudioOutput output, ITextSegmenter? segmenter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _output = output ?? throw new ArgumentNullException(nameof(output));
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
                var (position, duration) = OutputPosition();
                return new PlaybackStatus(_state, _currentFragment, _totalFragments,
                    Fraction(), _currentText, null, position, duration);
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
        {
            SetState(PlaybackState.Idle, string.Empty, 0, 0);
            return;
        }

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = Channel.CreateBounded<PreparedFragment>(
            new BoundedChannelOptions(request.PrefetchFragments + 1)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false
            });

        lock (_sync)
        {
            _lifetime = lifetime;
            _resumeSignal = null;
            _reader = channel.Reader;
            _segments = segments;
            _currentFragment = 0;
            _totalFragments = segments.Count;
            _currentText = segments[0].Text;
            _pausedPosition = TimeSpan.Zero;
        }

        SetState(PlaybackState.Preparing, segments[0].Text, 0, segments.Count);

        _engine.SetRate(request.Rate);
        _engine.SetVolume(request.Volume);
        _engine.SetPitch(request.Pitch);

        _worker = RunPipelineAsync(channel, request, lifetime.Token);
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        bool pause;
        lock (_sync)
        {
            pause = _state is PlaybackState.Playing or PlaybackState.Preparing;
            if (!pause)
                return;

            _resumeSignal?.TrySetResult();
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pausedPosition = _output.Position;
        }

        try
        {
            await _output.PauseAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "No se pudo pausar la salida de audio.", true, ex));
        }

        lock (_sync)
            SetState(PlaybackState.Paused, _currentText, _currentFragment, _totalFragments, _pausedPosition, _output.Duration);
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_state != PlaybackState.Paused)
                return;
        }

        try
        {
            await _output.ResumeAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "No se pudo reanudar la salida de audio.", true, ex));
        }

        lock (_sync)
        {
            _resumeSignal?.TrySetResult();
            _resumeSignal = null;
        }
        SetState(PlaybackState.Playing, _currentText, _currentFragment, _totalFragments);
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
                _reader = null;
                _segments = Array.Empty<TextSegment>();
            }

            try
            {
                await _output.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, "Error al detener la salida de audio.", true, ex));
            }

            var worker = _worker;
            _worker = null;
            if (worker is not null)
            {
                try { await worker.ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException) { /* esperado */ }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, ex.Message, false, ex));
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

    private async Task RunPipelineAsync(Channel<PreparedFragment> channel, PlaybackRequest request, CancellationToken ct)
    {
        var producer = ProduceAsync(channel.Writer, request, ct);
        var consumer = ConsumeAsync(channel.Reader, ct);

        try
        {
            await Task.WhenAll(producer, consumer).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
                SetState(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
        }
        catch (OperationCanceledException)
        {
            SetState(PlaybackState.Stopped, string.Empty, _currentFragment, _totalFragments);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id, ex.Message, false, ex));
            SetState(PlaybackState.Failed, _currentText, _currentFragment, _totalFragments);
        }
        finally
        {
            channel.Writer.TryComplete();
            await DrainAsync(channel.Reader).ConfigureAwait(false);
        }
    }

    private async Task ProduceAsync(ChannelWriter<PreparedFragment> writer, PlaybackRequest request, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<TextSegment> segments;
            lock (_sync) segments = _segments;

            for (var i = 0; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);

                var segment = segments[i];
                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                var audio = await SynthesizeWithRetryAsync(spoken, i, ct).ConfigureAwait(false);
                if (audio is null)
                    continue;

                try
                {
                    await writer.WriteAsync(new PreparedFragment(segment, audio), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await audio.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async Task<Stream?> SynthesizeWithRetryAsync(SpeechRequest request, int fragment, CancellationToken ct)
    {
        for (var attempt = 0; attempt <= MaxSynthesisRetries; attempt++)
        {
            try
            {
                return await _engine.SynthesizeAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                    $"Error al sintetizar el fragmento {fragment + 1}: {ex.Message}",
                    attempt < MaxSynthesisRetries, ex));

                if (attempt == MaxSynthesisRetries)
                    return null;

                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
        return null;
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

    private async Task ConsumeAsync(ChannelReader<PreparedFragment> reader, CancellationToken ct)
    {
        await foreach (var fragment in reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            await WaitWhilePausedAsync(ct).ConfigureAwait(false);

            lock (_sync)
            {
                _currentFragment = fragment.Segment.FragmentIndex;
                _currentText = fragment.Segment.Text;
            }
            SetState(PlaybackState.Playing, fragment.Segment.Text,
                fragment.Segment.FragmentIndex, fragment.Segment.FragmentCount);

            try
            {
                await _output.PlayAsync(fragment.Audio, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, new SpeechError(_engine.Id,
                    $"Error al reproducir el fragmento {fragment.Segment.FragmentIndex + 1}: {ex.Message}",
                    true, ex));
            }
            finally
            {
                await fragment.Audio.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Libera los streams pregenerados que no llegaron a reproducirse.</summary>
    private static async Task DrainAsync(ChannelReader<PreparedFragment> reader)
    {
        while (reader.TryRead(out var fragment))
            await fragment.Audio.DisposeAsync().ConfigureAwait(false);
    }

    private (TimeSpan Position, TimeSpan Duration) OutputPosition()
    {
        if (_state is PlaybackState.Playing or PlaybackState.Paused)
        {
            try { return (_output.Position, _output.Duration); }
            catch (ObjectDisposedException) { return (TimeSpan.Zero, TimeSpan.Zero); }
        }
        return (TimeSpan.Zero, TimeSpan.Zero);
    }

    private double Fraction() =>
        _totalFragments == 0 ? 0 : Math.Min(1.0, (double)(_currentFragment + 1) / _totalFragments);

    private void SetState(PlaybackState state, string text, int current, int total,
        TimeSpan? position = null, TimeSpan? duration = null)
    {
        TimeSpan pos, dur;
        lock (_sync)
        {
            _state = state;
            _currentText = text;
            _currentFragment = current;
            _totalFragments = total;
            if (position is null || duration is null)
            {
                pos = state is PlaybackState.Playing or PlaybackState.Paused
                    ? _pausedPosition : TimeSpan.Zero;
                dur = TimeSpan.Zero;
            }
            else
            {
                pos = position.Value;
                dur = duration.Value;
            }
        }
        StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
            total == 0 ? 0 : Math.Min(1.0, (double)(current + 1) / total), text, null, pos, dur));
    }

    private sealed record PreparedFragment(TextSegment Segment, Stream Audio);

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _engine.DisposeAsync().ConfigureAwait(false);
        await _output.DisposeAsync().ConfigureAwait(false);
        _stopGate.Dispose();
    }
}
