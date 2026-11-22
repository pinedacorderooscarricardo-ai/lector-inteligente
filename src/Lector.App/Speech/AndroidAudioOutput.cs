#if ANDROID
using Android.Media;
using Lector.Core.Audio;
using Lector.Core.Abstractions;

namespace Lector.App.Speech;

/// <summary>
/// Salida de audio de Android basada en <c>MediaPlayer</c>. Mantiene la posición
/// real del fragmento y permite pausar/reanudar sin reconstruir el audio. Acepta
/// tanto streams temporales generados por el sintetizador como streams en memoria.
/// </summary>
public sealed class AndroidAudioOutput : IAudioOutput
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MediaPlayer? _player;
    private TaskCompletionSource? _ended;
    private bool _disposed;
    private double _volume = 1.0;

    public AndroidAudioOutput(double volume = 1.0) => _volume = Math.Clamp(volume, 0, 1);

    public bool IsPlaying => _player?.IsPlaying == true;
    public TimeSpan Position => TimeSpan.FromMilliseconds(_player?.CurrentPosition ?? 0);
    public TimeSpan Duration => TimeSpan.FromMilliseconds(_player?.Duration ?? 0);

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopInternal();

            var player = new MediaPlayer();
            _player = player;

            if (audio is TempAudioFileStream temporary)
                player.SetDataSource(temporary.FilePath);
            else
                player.SetDataSource(new StreamMediaDataSource(audio));

            player.SetVolume((float)_volume, (float)_volume);

            var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ended = completed;

            player.SetOnPreparedListener(new PreparedListener(_ => prepared.TrySetResult()));
            player.SetOnCompletionListener(new CompletionListener(_ => Complete()));
            player.SetOnErrorListener(new ErrorListener((_, _, _) =>
            {
                Complete();
                prepared.TrySetException(new InvalidOperationException("Error del reproductor de audio de Android."));
                return true;
            }));

            using var registration = ct.Register(Complete);
            player.PrepareAsync();
            await prepared.Task.WaitAsync(ct).ConfigureAwait(false);

            if (!ct.IsCancellationRequested)
                player.Start();

            await completed.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_player?.IsPlaying == true)
            _player.Pause();
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_player is not null && !_player.IsPlaying)
            _player.Start();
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
        Complete();
        var player = _player;
        _player = null;
        if (player is null) return;

        try
        {
            if (player.IsPlaying)
                player.Stop();
        }
        catch (Java.Lang.IllegalStateException) { }
        finally
        {
            player.Release();
        }
    }

    private void Complete()
    {
        var pending = Interlocked.Exchange(ref _ended, null);
        pending?.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _gate.Dispose();
    }

    private sealed class StreamMediaDataSource : MediaDataSource
    {
        private readonly Stream _stream;
        private readonly long _size;

        public StreamMediaDataSource(Stream stream)
        {
            _stream = stream;
            _size = stream.CanSeek ? stream.Length : -1;
        }

        public override long Size => _size;

        public override int ReadAt(long position, byte[] buffer, int offset, int size)
        {
            if (_stream.CanSeek)
                _stream.Position = position;
            return _stream.Read(buffer, offset, size);
        }

        public override void Close() { }
    }

    private sealed class PreparedListener : Java.Lang.Object, MediaPlayer.IOnPreparedListener
    {
        private readonly Action<MediaPlayer> _action;
        public PreparedListener(Action<MediaPlayer> action) => _action = action;
        public void OnPrepared(MediaPlayer mp) => _action(mp);
    }

    private sealed class CompletionListener : Java.Lang.Object, MediaPlayer.IOnCompletionListener
    {
        private readonly Action<MediaPlayer> _action;
        public CompletionListener(Action<MediaPlayer> action) => _action = action;
        public void OnCompletion(MediaPlayer mp) => _action(mp);
    }

    private sealed class ErrorListener : Java.Lang.Object, MediaPlayer.IOnErrorListener
    {
        private readonly Func<MediaPlayer, MediaError, int, bool> _action;
        public ErrorListener(Func<MediaPlayer, MediaError, int, bool> action) => _action = action;
        public bool OnError(MediaPlayer mp, MediaError what, int extra) => _action(mp, what, extra);
    }
}
#endif
