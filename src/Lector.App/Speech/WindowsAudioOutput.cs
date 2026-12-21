#if WINDOWS
using System.Diagnostics;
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
    // Plazo de confirmación de pausa/reanudación: MediaPlayer aplica ambos cambios
    // de forma asíncrona, así que el estado se espera por evento con un tope.
    private static readonly TimeSpan PauseConfirmTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResumeConfirmTimeout = TimeSpan.FromSeconds(5);

    private readonly MediaPlayer _player = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TaskCompletionSource? _ended;
    private MemoryStream? _ownedBuffer;
    private MediaSource? _currentSource;
    // Versión de parada: StopAsync la incrementa antes de Complete() para que
    // un PlayAsync que aún no instaló su TCS no pierda el aviso de parada.
    private int _stopVersion;
    private int _disposed;
    private bool _pausedByUs;
    // Pausa pedida mientras el reproductor aún se preparaba: PlayAsync la honra
    // en cuanto arranca para no reproducir el fragmento entero en pausa.
    private int _pauseRequested;
    private long _prepareTicks;
    private long _startTicks;
    private int _playbackErrors;

    public WindowsAudioOutput()
    {
        _player.MediaEnded += (_, _) => Complete();
        _player.MediaFailed += (_, args) =>
        {
            Interlocked.Increment(ref _playbackErrors);
            Fail(new InvalidOperationException(
                $"Error del reproductor de Windows: {args.ErrorMessage} (código {args.Error})."));
        };
        // MediaEnded es el evento canónico de fin de reproducción: MediaPlaybackState
        // no tiene valor 'Ended' en la API de WinRT.
    }

    // Getters protegidos: tras Dispose() el acceso WinRT puede lanzar, y el
    // motor consulta estas propiedades en cada actualización de estado.
    public bool IsPlaying
    {
        get
        {
            try { return _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing; }
            catch (Exception) { return false; }
        }
    }

    public TimeSpan Position
    {
        get
        {
            try { return _player.PlaybackSession.Position; }
            catch (Exception) { return TimeSpan.Zero; }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            try { return _player.PlaybackSession.NaturalDuration; }
            catch (Exception) { return TimeSpan.Zero; }
        }
    }

    /// <summary>Duración de la última preparación de fuente (medición en dispositivo).</summary>
    public TimeSpan LastPrepareDuration => TimeSpan.FromTicks(Interlocked.Read(ref _prepareTicks));

    /// <summary>Duración del último inicio de reproducción.</summary>
    public TimeSpan LastStartLatency => TimeSpan.FromTicks(Interlocked.Read(ref _startTicks));

    /// <summary>Errores notificados por MediaPlayer desde el inicio.</summary>
    public int PlaybackErrors => Volatile.Read(ref _playbackErrors);

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // Se captura antes de esperar la compuerta: si un StopAsync llega
        // mientras tanto, este Play no debe arrancar después.
        var stopVersion = Volatile.Read(ref _stopVersion);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopVersion) != stopVersion)
            {
                StopInternal();
                return;
            }

            StopInternal();
            _pausedByUs = false;

            // Si el stream no es un MemoryStream se copia una vez. Esa copia es
            // propiedad de esta salida y debe liberarse al cambiar de fragmento;
            // el stream del llamador lo libera el motor de reproducción.
            var memory = audio as MemoryStream;
            if (memory is null)
            {
                memory = await SpeechStreamCopier.CopyToMemoryAsync(audio, ct).ConfigureAwait(false);
                _ownedBuffer = memory;
            }

            if (Volatile.Read(ref _stopVersion) != stopVersion)
            {
                StopInternal();
                return;
            }
            memory.Position = 0;

            // El TCS de fin se crea ANTES de asignar la fuente: un MediaFailed
            // al abrirla encontraba antes _ended a null (el anterior completado
            // por StopInternal) y su error se perdía, colgando PlayAsync.
            // Se conserva la referencia LOCAL además de la de campo: un
            // StopAsync concurrente (que completa y anula el campo antes de
            // tomar la compuerta) o un MediaFailed no pueden dejar la espera
            // con un NullReferenceException en vez de una parada o un fallo.
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _ended, ended)?.TrySetResult();

            if (Volatile.Read(ref _stopVersion) != stopVersion)
            {
                // StopAsync llegó antes de instalar este TCS: Complete() no lo
                // vio. Se limpia aquí sin arrancar la fuente.
                StopInternal();
                return;
            }

            var prepareClock = Stopwatch.StartNew();
            var source = MediaSource.CreateFromStream(memory.AsRandomAccessStream(), "audio/wav");
            _currentSource = source;
            _player.Source = source;
            prepareClock.Stop();
            Interlocked.Exchange(ref _prepareTicks, prepareClock.ElapsedTicks);
            using var registration = ct.Register(Complete);
            var startClock = Stopwatch.StartNew();
            _player.Play();
            startClock.Stop();
            Interlocked.Exchange(ref _startTicks, startClock.ElapsedTicks);

            // La pausa pudo pedirse durante la preparación, cuando todavía no
            // había audio sonando: se honra aquí, al arrancar, para no
            // reproducir el fragmento completo con el estado ya en Paused.
            if (Volatile.Read(ref _pauseRequested) != 0)
            {
                _player.Pause();
                // Si el fragmento terminó en la ventana, no hay pausa real que
                // reanudar (Play() repetiría audio ya oído).
                if (!ended.Task.IsCompleted)
                    _pausedByUs = true;
            }

            await ended.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Ningún fallo (cancelación, MediaFailed...) deja fuente o búfer
            // propio retenidos hasta la próxima llamada.
            StopInternal();
            throw;
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Se registra antes de mirar el estado: si el fragmento aún se está
        // preparando, PlayAsync la aplicará en cuanto arranque.
        Interlocked.Exchange(ref _pauseRequested, 1);
        var session = _player.PlaybackSession;
        // Durante Preparing/Buffering (o tras MediaEnded) no hay audio sonando:
        // la pausa es diferida y solo cierra la compuerta del productor.
        if (session.PlaybackState != MediaPlaybackState.Playing)
            return;

        // MediaPlayer.Pause() no cambia el estado de forma síncrona: leerlo justo
        // después podía devolver todavía Playing y declarar un fallo falso (D-02
        // intermitente en la suite de integración). Se espera el cambio real por
        // evento, con plazo, en vez de marcar la pausa a ciegas o fallar antes de
        // tiempo.
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStateChanged(MediaPlaybackSession sender, object args)
        {
            if (sender.PlaybackState is MediaPlaybackState.Paused or MediaPlaybackState.None)
                paused.TrySetResult();
        }

        session.PlaybackStateChanged += OnStateChanged;
        try
        {
            _player.Pause();
            // El evento pudo ocurrir antes de la suscripción: se comprueba el estado.
            if (session.PlaybackState is MediaPlaybackState.Paused or MediaPlaybackState.None)
                paused.TrySetResult();

            try
            {
                await paused.Task.WaitAsync(PauseConfirmTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // No se declara pausa: se retira la petición para que un
                // fragmento futuro no quede pausado por una pausa que el motor
                // dará por fallida.
                Interlocked.Exchange(ref _pauseRequested, 0);
                throw new InvalidOperationException(
                    "El reproductor de Windows no pudo pausar la reproducción en curso.");
            }

            // Solo se reanuda una pausa real: si el fragmento terminó en la ventana
            // de la pausa (la espera de fin ya se completó), no hay nada que
            // reanudar y Play() repetiría audio ya oído.
            if (session.PlaybackState == MediaPlaybackState.Paused &&
                Volatile.Read(ref _ended) is not null)
                _pausedByUs = true;
        }
        finally
        {
            session.PlaybackStateChanged -= OnStateChanged;
        }
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Una reanudación descarta cualquier pausa diferida aún no aplicada.
        Interlocked.Exchange(ref _pauseRequested, 0);
        // Solo se reanuda una pausa real: si la pausa fue diferida (no había audio)
        // abrir la compuerta es suficiente y llamar a Play() replayaría el fragmento.
        if (!_pausedByUs)
            return;

        var session = _player.PlaybackSession;
        // Simétrico a la pausa: Play() tampoco garantiza el estado Playing al
        // volver, así que se confirma por evento antes de dar la reanudación por hecha.
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStateChanged(MediaPlaybackSession sender, object args)
        {
            if (sender.PlaybackState == MediaPlaybackState.Playing)
                playing.TrySetResult();
        }

        session.PlaybackStateChanged += OnStateChanged;
        try
        {
            _player.Play();
            if (session.PlaybackState == MediaPlaybackState.Playing)
                playing.TrySetResult();

            try
            {
                await playing.Task.WaitAsync(ResumeConfirmTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Se conserva _pausedByUs: el motor mantiene Paused y puede reintentar.
                throw new InvalidOperationException(
                    "El reproductor de Windows no pudo reanudar la reproducción en curso.");
            }

            _pausedByUs = false;
        }
        finally
        {
            session.PlaybackStateChanged -= OnStateChanged;
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        // Igual que en Android: se libera la espera antes de tomar el gate para
        // evitar un bloqueo mutuo con un PlayAsync esperando el final del fragmento.
        // La versión cubre la ventana en que PlayAsync aún no instaló su TCS.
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
        // MediaPlayer no expone Stop(): se pausa y se libera la fuente, que además
        // es la que mantiene vivo el stream de audio del fragmento. La limpieza de
        // fuente/búfer va en finally para ejecutarse aunque la llamada WinRT falle.
        try
        {
            if (_player.PlaybackSession.PlaybackState != MediaPlaybackState.None)
                _player.Pause();
            _player.Source = null;
        }
        finally
        {
            Complete();
            var source = Interlocked.Exchange(ref _currentSource, null);
            source?.Dispose();
            ReleaseOwnedBuffer();
        }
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

    private void Fail(Exception error)
    {
        var pending = Interlocked.Exchange(ref _ended, null);
        pending?.TrySetException(error);
    }

    public async ValueTask DisposeAsync()
    {
        // Idempotente y atómico: dos llamadas concurrentes no deben detener ni
        // liberar el reproductor dos veces.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try { _player.Dispose(); }
            finally { _gate.Dispose(); }
        }
    }
}
#endif
