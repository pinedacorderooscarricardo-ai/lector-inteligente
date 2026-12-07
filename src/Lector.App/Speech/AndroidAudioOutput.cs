#if ANDROID
using System.Diagnostics;
using Android.Media;
using Stream = System.IO.Stream;
using Lector.Core.Audio;
using Lector.Core.Abstractions;

namespace Lector.App.Speech;

/// <summary>
/// Salida de audio de Android basada en <c>MediaPlayer</c>. El reproductor se reutiliza
/// entre fragmentos (Reset + PrepareAsync) en lugar de crearse y liberarse en cada
/// transición, lo que elimina la latencia de construcción del reproductor. Los
/// listeners se crean una sola vez para no acumular referencias Java por fragmento.
/// Acepta temporales acotados del sintetizador y streams en memoria.
/// </summary>
public sealed class AndroidAudioOutput : IAudioOutput
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IPlatformAudioSynthesizer? _synthesizer;
    private readonly PreparedListener _preparedListener;
    private readonly CompletionListener _completionListener;
    private readonly ErrorListener _errorListener;

    private MediaPlayer? _player;
    private TempAudioFileStream? _fallbackBuffer;
    private TaskCompletionSource? _prepared;
    private TaskCompletionSource? _ended;
    private double _volume = 1.0;
    private bool _disposed;
    private bool _pausedByUs;
    private long _prepareTicks;
    private long _startTicks;
    private int _playbackErrors;

    public AndroidAudioOutput(IPlatformAudioSynthesizer? synthesizer = null, double volume = 1.0)
    {
        _synthesizer = synthesizer;
        _volume = Math.Clamp(volume, 0, 1);
        _preparedListener = new PreparedListener(() => Interlocked.Exchange(ref _prepared, null)?.TrySetResult());
        _completionListener = new CompletionListener(Complete);
        // Un error durante la reproducción debe fallar la tarea de PlayAsync; señalarla
        // como "completada" ocultaba el fallo al motor de reproducción.
        _errorListener = new ErrorListener((_, what, extra) =>
        {
            Interlocked.Increment(ref _playbackErrors);
            Fail(new InvalidOperationException($"Error del reproductor de audio de Android ({what}, extra={extra})."));
            return true;
        });
    }

    public bool IsPlaying => _player?.IsPlaying == true;
    public TimeSpan Position => TimeSpan.FromMilliseconds(_player?.CurrentPosition ?? 0);
    public TimeSpan Duration => TimeSpan.FromMilliseconds(_player?.Duration ?? 0);

    /// <summary>Duración de la última preparación (medición de latencia en dispositivo).</summary>
    public TimeSpan LastPrepareDuration => TimeSpan.FromTicks(Interlocked.Read(ref _prepareTicks));

    /// <summary>Duración del último inicio de reproducción.</summary>
    public TimeSpan LastStartLatency => TimeSpan.FromTicks(Interlocked.Read(ref _startTicks));

    /// <summary>Errores notificados por el reproductor nativo desde el inicio.</summary>
    public int PlaybackErrors => Volatile.Read(ref _playbackErrors);

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Reutiliza el reproductor: Stop + Reset conserva el objeto nativo y evita
            // el coste de Create/Release en cada cambio de fragmento.
            StopInternal();
            _pausedByUs = false;

            var player = _player ??= new MediaPlayer();

            if (audio is TempAudioFileStream temporary)
            {
                player.SetDataSource(temporary.FilePath);
            }
            else if (OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                player.SetDataSource(new StreamMediaDataSource(audio));
            }
            else
            {
                // MediaDataSource llegó en API 23. En Android 5.x se copia el
                // fragmento a un temporal privado que se libera al detenerlo.
                Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
                var path = Path.Combine(Path.GetTempPath(), $"lector-out-{Guid.NewGuid():N}.wav");
                try
                {
                    await using (var file = File.Create(path))
                        await audio.CopyToAsync(file, ct).ConfigureAwait(false);
                    var fallback = new TempAudioFileStream(path);
                    _fallbackBuffer = fallback;
                    player.SetDataSource(fallback.FilePath);
                }
                catch
                {
                    // Ni la copia ni la preparación del reproductor pueden dejar el
                    // temporal huérfano: se libera aquí antes de propagar.
                    Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
                    try { File.Delete(path); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    throw;
                }
            }

            var volume = Math.Clamp(_synthesizer?.Volume ?? _volume, 0, 1);
            player.SetVolume((float)volume, (float)volume);

            // Los listeners se vuelven a asignar tras Reset para no depender de si
            // la plataforma los conserva entre estados.
            player.SetOnPreparedListener(_preparedListener);
            player.SetOnCompletionListener(_completionListener);
            player.SetOnErrorListener(_errorListener);

            var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _prepared = prepared;
            _ended = completed;

            using var registration = ct.Register(Complete);
            var prepareClock = Stopwatch.StartNew();
            player.PrepareAsync();
            await prepared.Task.WaitAsync(ct).ConfigureAwait(false);
            prepareClock.Stop();
            Interlocked.Exchange(ref _prepareTicks, prepareClock.ElapsedTicks);

            // Si se detuvo mientras se preparaba, Complete() ya señalizó 'completed':
            // no se inicia un fragmento que el usuario canceló.
            if (ct.IsCancellationRequested || completed.Task.IsCompleted)
                return;

            var startClock = Stopwatch.StartNew();
            player.Start();
            startClock.Stop();
            Interlocked.Exchange(ref _startTicks, startClock.ElapsedTicks);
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
        var player = _player;
        if (player is not null && player.IsPlaying)
        {
            player.Pause();
            // Confirmación real: si sigue sonando, el motor no debe publicar Paused.
            if (player.IsPlaying)
                throw new InvalidOperationException("El reproductor de Android no pudo pausar la reproducción en curso.");
            _pausedByUs = true;
        }
        // Si no había audio, la pausa es diferida: no hay nada que confirmar.
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Solo se reanuda una pausa real. Con una pausa diferida el reproductor
        // puede estar en PlaybackCompleted: Start() replayaría el fragmento anterior.
        if (!_pausedByUs)
            return Task.CompletedTask;

        var player = _player;
        _pausedByUs = false;
        if (player is null)
            return Task.CompletedTask;

        player.Start();
        if (!player.IsPlaying)
            throw new InvalidOperationException("El reproductor de Android no pudo reanudar la reproducción.");
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        // Se despierta primero a la reproducción en curso: si esta espera a que
        // termine el fragmento, solo puede liberar el semáforo si se le señaliza
        // antes de intentar tomarlo aquí.
        Complete();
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
        _pausedByUs = false;
        Complete();
        Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
        var player = _player;
        if (player is null) return;

        try
        {
            if (player.IsPlaying)
                player.Stop();
            player.Reset();
        }
        catch (Java.Lang.IllegalStateException)
        {
            ReleasePlayer(player);
        }
    }

    private void ReleasePlayer(MediaPlayer player)
    {
        try
        {
            player.Release();
            player.Dispose();
        }
        catch (Java.Lang.IllegalStateException) { }
        finally
        {
            if (ReferenceEquals(_player, player))
                _player = null;
        }
    }

    private void Complete()
    {
        Interlocked.Exchange(ref _ended, null)?.TrySetResult();
        Interlocked.Exchange(ref _prepared, null)?.TrySetResult();
    }

    private void Fail(Exception error)
    {
        Interlocked.Exchange(ref _ended, null)?.TrySetException(error);
        Interlocked.Exchange(ref _prepared, null)?.TrySetException(error);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        var player = _player;
        if (player is not null)
            ReleasePlayer(player);

        _preparedListener.Dispose();
        _completionListener.Dispose();
        _errorListener.Dispose();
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

        public override int ReadAt(long position, byte[]? buffer, int offset, int size)
        {
            if (buffer is null || size <= 0)
                return 0;
            if (_stream.CanSeek)
                _stream.Position = position;
            return _stream.Read(buffer, offset, size);
        }

        public override void Close() { }
    }

    private sealed class PreparedListener : Java.Lang.Object, MediaPlayer.IOnPreparedListener
    {
        private readonly Action _action;
        public PreparedListener(Action action) => _action = action;
        public void OnPrepared(MediaPlayer? mp) => _action();
    }

    private sealed class CompletionListener : Java.Lang.Object, MediaPlayer.IOnCompletionListener
    {
        private readonly Action _action;
        public CompletionListener(Action action) => _action = action;
        public void OnCompletion(MediaPlayer? mp) => _action();
    }

    private sealed class ErrorListener : Java.Lang.Object, MediaPlayer.IOnErrorListener
    {
        private readonly Func<MediaPlayer?, MediaError, int, bool> _action;
        public ErrorListener(Func<MediaPlayer?, MediaError, int, bool> action) => _action = action;
        public bool OnError(MediaPlayer? mp, MediaError what, int extra) => _action(mp, what, extra);
    }
}
#endif
