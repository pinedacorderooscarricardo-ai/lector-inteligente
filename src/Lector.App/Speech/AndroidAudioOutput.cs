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
    /// <summary>
    /// Prefijo de los WAV temporales de la ruta de respaldo (Android &lt; 23).
    /// Compartido con el barrido de huérfanos del sintetizador: un proceso que
    /// muere a mitad no debe dejar audio del texto del usuario para siempre.
    /// </summary>
    internal const string FallbackTempPrefix = "lector-out-";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IPlatformAudioSynthesizer? _synthesizer;
    private readonly PreparedListener _preparedListener;
    private readonly CompletionListener _completionListener;
    private readonly ErrorListener _errorListener;

    private MediaPlayer? _player;
    private TempAudioFileStream? _fallbackBuffer;
    // MediaDataSource instalado en el reproductor: el adaptador conserva su
    // propiedad y lo cierra tras Reset/Release (el MediaPlayer no garantiza
    // llamar a Close por sí mismo, y el lector puede poseer una copia en memoria).
    private StreamMediaDataSource? _dataSource;
    private TaskCompletionSource? _prepared;
    private TaskCompletionSource? _ended;
    // Versión de parada: un StopAsync incrementa antes de Complete() para que
    // un PlayAsync que aún no había instalado sus TCS no pierda el aviso.
    private int _stopVersion;
    private double _volume = 1.0;
    private int _disposed;
    private bool _pausedByUs;
    // Pausa pedida mientras el reproductor aún se preparaba: PlayAsync la honra
    // en cuanto arranca para no reproducir el fragmento entero en pausa.
    private int _pauseRequested;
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

    public bool IsPlaying
    {
        get
        {
            // Captura en local: ReleasePlayer puede anular _player en otro hilo
            // entre la comprobación y el uso.
            var player = _player;
            return player is not null && IsPlayingSafe(player);
        }
    }

    /// <summary>
    /// <c>MediaPlayer.IsPlaying</c> lanza <c>IllegalStateException</c> en el
    /// estado de error: consultarlo no debe tumbar la pausa/reanudación.
    /// </summary>
    private static bool IsPlayingSafe(MediaPlayer player)
    {
        try { return player.IsPlaying; }
        catch (Java.Lang.IllegalStateException) { return false; }
        catch (ObjectDisposedException) { return false; }
    }
    // CurrentPosition/Duration lanzan IllegalStateException en Idle/Error:
    // el motor los consulta en cada StatusChanged y no pueden tumbarlo.
    public TimeSpan Position
    {
        get
        {
            try { return TimeSpan.FromMilliseconds(_player?.CurrentPosition ?? 0); }
            catch (Java.Lang.IllegalStateException) { return TimeSpan.Zero; }
            catch (ObjectDisposedException) { return TimeSpan.Zero; }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            try { return TimeSpan.FromMilliseconds(_player?.Duration ?? 0); }
            catch (Java.Lang.IllegalStateException) { return TimeSpan.Zero; }
            catch (ObjectDisposedException) { return TimeSpan.Zero; }
        }
    }

    /// <summary>Duración de la última preparación (medición de latencia en dispositivo).</summary>
    public TimeSpan LastPrepareDuration => TimeSpan.FromTicks(Interlocked.Read(ref _prepareTicks));

    /// <summary>Duración del último inicio de reproducción.</summary>
    public TimeSpan LastStartLatency => TimeSpan.FromTicks(Interlocked.Read(ref _startTicks));

    /// <summary>Errores notificados por el reproductor nativo desde el inicio.</summary>
    public int PlaybackErrors => Volatile.Read(ref _playbackErrors);

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // Se captura antes de esperar la compuerta: si un StopAsync se completa
        // (o queda esperando) mientras tanto, este Play no debe arrancar después.
        var stopVersion = Volatile.Read(ref _stopVersion);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopVersion) != stopVersion)
            {
                StopInternal();
                return;
            }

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
                // MediaDataSource lee por posición (ReadAt): un stream no
                // buscable no puede atender retrocesos ni relecturas de la
                // cabecera. Se materializa una copia propia (el fragmento es
                // acotado) y el llamador conserva la propiedad del original.
                Stream streamToWrap = audio;
                var ownsStream = false;
                if (!audio.CanSeek)
                {
                    streamToWrap = await SpeechStreamCopier.CopyToMemoryAsync(audio, ct).ConfigureAwait(false);
                    ownsStream = true;
                }

                var dataSource = new StreamMediaDataSource(streamToWrap, ownsStream,
                    () => Interlocked.Increment(ref _playbackErrors));
                try
                {
                    player.SetDataSource(dataSource);
                }
                catch
                {
                    dataSource.Close();
                    throw;
                }
                _dataSource = dataSource;
            }
            else
            {
                // MediaDataSource llegó en API 23. En Android 5.x se copia el
                // fragmento a un temporal privado que se libera al detenerlo.
                Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
                var path = Path.Combine(Path.GetTempPath(), $"{FallbackTempPrefix}{Guid.NewGuid():N}.wav");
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
            // Intercambio atómico como en la salida de Windows: los listeners
            // nativos leen estos campos desde hilos propios con Interlocked y
            // una asignación simple competía con ellos sin sincronización.
            Interlocked.Exchange(ref _prepared, prepared)?.TrySetResult();
            Interlocked.Exchange(ref _ended, completed)?.TrySetResult();

            if (Volatile.Read(ref _stopVersion) != stopVersion)
            {
                // El StopAsync llegó entre la compuerta y la instalación de los
                // TCS: su Complete() no vio estas tareas, así que se limpia aquí.
                StopInternal();
                return;
            }

            using var registration = ct.Register(Complete);
            var prepareClock = Stopwatch.StartNew();
            player.PrepareAsync();
            await prepared.Task.WaitAsync(ct).ConfigureAwait(false);
            prepareClock.Stop();
            Interlocked.Exchange(ref _prepareTicks, prepareClock.ElapsedTicks);

            // Si se detuvo mientras se preparaba, Complete() ya señalizó 'completed':
            // no se inicia un fragmento que el usuario canceló.
            if (ct.IsCancellationRequested || completed.Task.IsCompleted ||
                Volatile.Read(ref _stopVersion) != stopVersion)
            {
                StopInternal();
                return;
            }

            var startClock = Stopwatch.StartNew();
            player.Start();
            startClock.Stop();
            Interlocked.Exchange(ref _startTicks, startClock.ElapsedTicks);

            // La pausa pudo pedirse durante la preparación, cuando todavía no
            // había audio sonando: se honra aquí, al arrancar, para no
            // reproducir el fragmento completo con el estado ya en Paused.
            if (Volatile.Read(ref _pauseRequested) != 0 && IsPlayingSafe(player))
            {
                player.Pause();
                _pausedByUs = true;
            }

            await completed.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Ningún fallo (cancelación, error nativo, SetDataSource...) deja el
            // reproductor con una fuente o temporal vivos hasta la próxima llamada.
            StopInternal();
            throw;
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Se registra antes de mirar el estado: si el fragmento aún se está
        // preparando, PlayAsync la aplicará en cuanto arranque.
        Interlocked.Exchange(ref _pauseRequested, 1);
        var player = _player;
        if (player is not null && IsPlayingSafe(player))
        {
            player.Pause();
            // Confirmación real: si sigue sonando, el motor no debe publicar Paused.
            if (IsPlayingSafe(player))
            {
                Interlocked.Exchange(ref _pauseRequested, 0);
                throw new InvalidOperationException("El reproductor de Android no pudo pausar la reproducción en curso.");
            }
            _pausedByUs = true;
        }
        // Si no había audio, la pausa es diferida: no hay nada que confirmar.
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Una reanudación descarta cualquier pausa diferida aún no aplicada.
        Interlocked.Exchange(ref _pauseRequested, 0);
        // Solo se reanuda una pausa real. Con una pausa diferida el reproductor
        // puede estar en PlaybackCompleted: Start() replayaría el fragmento anterior.
        if (!_pausedByUs)
            return Task.CompletedTask;

        var player = _player;
        if (player is null)
        {
            _pausedByUs = false;
            return Task.CompletedTask;
        }

        // La marca solo se retira cuando Start confirma el sonido: si Start
        // lanza, la pausa sigue siendo nuestra y se puede reintentar/depurar.
        player.Start();
        if (!IsPlayingSafe(player))
            throw new InvalidOperationException("El reproductor de Android no pudo reanudar la reproducción.");
        _pausedByUs = false;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        // Incrementar la versión y despertar a la reproducción en curso antes de
        // tomar la compuerta: si PlayAsync aún no había instalado sus TCS, la
        // versión le indica que no debe arrancar (antes ese aviso se perdía).
        Interlocked.Increment(ref _stopVersion);
        Complete();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopInternal();
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    private void StopInternal()
    {
        _pausedByUs = false;
        Interlocked.Exchange(ref _pauseRequested, 0);
        Complete();
        try
        {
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
        finally
        {
            // Reset/Release ya no usan la fuente: recién entonces se cierra el
            // MediaDataSource (y su copia en memoria si la poseía) y el temporal
            // de respaldo. Ambos en finally: un fallo nativo no deja fugas.
            Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
            ReleaseDataSource();
        }
    }

    private void ReleaseDataSource()
    {
        var dataSource = Interlocked.Exchange(ref _dataSource, null);
        dataSource?.Close();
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
        // Idempotente y atómico: dos llamadas concurrentes no deben liberar el
        // reproductor ni los listeners dos veces.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                var player = _player;
                if (player is not null)
                    ReleasePlayer(player);
            }
            finally
            {
                try
                {
                    Interlocked.Exchange(ref _fallbackBuffer, null)?.Dispose();
                    ReleaseDataSource();
                }
                finally
                {
                    try
                    {
                        _preparedListener.Dispose();
                        _completionListener.Dispose();
                        _errorListener.Dispose();
                    }
                    finally
                    {
                        _gate.Dispose();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Puente a <c>MediaDataSource.ReadAt</c>: la lógica (posiciones, lecturas
    /// parciales, EOF = -1, streams no buscables, concurrencia) vive en
    /// <see cref="PositionedStreamReader"/>, probada en el núcleo. Aquí solo se
    /// traduce el contrato: ninguna excepción puede cruzar el callback nativo.
    /// </summary>
    private sealed class StreamMediaDataSource : MediaDataSource
    {
        private readonly PositionedStreamReader _reader;
        private readonly Action? _onReadError;

        public StreamMediaDataSource(Stream stream, bool ownsStream = false, Action? onReadError = null)
        {
            _reader = new PositionedStreamReader(stream, ownsStream);
            _onReadError = onReadError;
        }

        public override long Size => _reader.Size;

        public override int ReadAt(long position, byte[]? buffer, int offset, int size)
        {
            if (buffer is null)
                return -1;
            try
            {
                return _reader.ReadAt(position, buffer, offset, size);
            }
            catch (Exception)
            {
                // Argumentos imposibles, stream liberado o error de lectura:
                // -1 señala EOF al reproductor sin tumbar el proceso vía JNI.
                // El error se cuenta: un fragmento truncado por esta vía debe
                // verse en PlaybackErrors, no solo como fin de audio limpio.
                _onReadError?.Invoke();
                return -1;
            }
        }

        // Libera el lector; solo dispone del stream si la copia es propia
        // (stream no buscable materializado en PlayAsync).
        public override void Close() => _reader.Dispose();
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
