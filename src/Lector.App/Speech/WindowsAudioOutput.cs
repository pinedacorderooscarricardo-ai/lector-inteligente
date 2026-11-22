#if WINDOWS
using Lector.Core.Abstractions;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Lector.App.Speech;

/// <summary>
/// Salida de audio de Windows basada en <c>MediaPlayer</c>. Expone posición real
/// y permite pausar/reanudar sin perder el punto de reproducción ni reconstruir
/// el stream. Reproduce los streams generados por <see cref="WindowsSpeechSynthesizer"/>.
/// </summary>
public sealed class WindowsAudioOutput : IAudioOutput
{
    private readonly MediaPlayer _player = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TaskCompletionSource? _ended;
    private MemoryStream? _ownedBuffer;
    private bool _disposed;

    public WindowsAudioOutput()
    {
        _player.MediaEnded += (_, _) => Complete();
        _player.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            if (session.PlaybackState == MediaPlaybackState.Ended)
                Complete();
        };
    }

    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public TimeSpan Position => _player.PlaybackSession.Position;
    public TimeSpan Duration => _player.PlaybackSession.NaturalDuration;

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopInternal();

            // Si el stream no es un MemoryStream se copia una vez. Esa copia es
            // propiedad de esta salida y debe liberarse al cambiar de fragmento;
            // el stream del llamador lo libera el motor de reproducción.
            var memory = audio as MemoryStream;
            if (memory is null)
            {
                memory = await CopyAsync(audio, ct).ConfigureAwait(false);
                _ownedBuffer = memory;
            }
            memory.Position = 0;

            var source = MediaSource.CreateFromStream(memory.AsRandomAccessStream(), "audio/wav");
            _player.SetMediaSource(source);

            _ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(Complete);
            _player.Play();
            await _ended.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_player.PlaybackSession.CanPause)
            _player.Pause();
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused)
            _player.Play();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopInternal();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopInternal()
    {
        if (_player.PlaybackSession.PlaybackState != MediaPlaybackState.None)
            _player.Stop();
        Complete();
        ReleaseOwnedBuffer();
    }

    private void ReleaseOwnedBuffer()
    {
        var buffer = Interlocked.Exchange(ref _ownedBuffer, null);
        buffer?.Dispose();
    }

    private void Complete()
    {
        var pending = Interlocked.Exchange(ref _ended, null);
        pending?.TrySetResult();
    }

    private static async Task<MemoryStream> CopyAsync(Stream source, CancellationToken ct)
    {
        var memory = new MemoryStream();
        await source.CopyToAsync(memory, ct).ConfigureAwait(false);
        return memory;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _player.Dispose();
        _gate.Dispose();
    }
}
#endif
