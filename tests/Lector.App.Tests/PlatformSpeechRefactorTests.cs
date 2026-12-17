using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

/// <summary>
/// Pruebas de comportamiento de la capa de plataformas frente a los contratos de
/// Core: este proyecto no referencia <c>Lector.App</c> (los adaptadores MAUI
/// Android/Windows no se pueden instanciar aquí ni en esta máquina), así que se
/// ejercitan los motores de reproducción y el coordinador reales con dobles que
/// imitan la semántica de los adaptadores (síntesis nativa que puede terminar
/// tarde tras un Stop, cancelación durante la síntesis, fallos de inicialización
/// del motor). Sin audio físico: ningún resultado de dispositivo se inventa aquí.
/// Todo sincroniza con TCS: los únicos tiempos límite son guardas para que un
/// interbloqueo falle en vez de colgar la suite.
/// </summary>
public class PlatformSpeechRefactorTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OldSession_LateSynthesisAfterStop_DoesNotPublishCompletedOrErrors()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedPlatformEngine();
        var output = new GatedAudioOutput { BlockPlayback = true };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        var statuses = new List<PlaybackState>();
        var errors = new List<SpeechError>();
        var sync = new object();
        playback.StatusChanged += (_, s) => { lock (sync) statuses.Add(s.State); };
        playback.ErrorOccurred += (_, e) => { lock (sync) errors.Add(e); };

        // La síntesis queda atrapada en el "nativo" hasta que Stop() la libera
        // devolviendo audio, como el callback tardío de Android/Windows: la
        // sesión ya está cancelada cuando el audio llega.
        engine.SynthesisRelease = NewTcs();
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await engine.SynthesisStarted.Task.WaitAsync(TestTimeout);

        var stop = playback.StopAsync();
        await stop.WaitAsync(TestTimeout);

        int errorsAfterStop;
        lock (sync)
        {
            Assert.Contains(PlaybackState.Stopped, statuses);
            Assert.DoesNotContain(PlaybackState.Completed, statuses);
            errorsAfterStop = errors.Count;
        }
        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // Una sesión nueva no hereda ni la publicación ni la reserva de la vieja.
        engine.SynthesisRelease = null;
        output.BlockPlayback = false;
        await playback.PlayAsync(new PlaybackRequest("tres cuatro", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        lock (sync)
        {
            Assert.Single(statuses, s => s == PlaybackState.Completed);
            Assert.True(statuses.IndexOf(PlaybackState.Stopped) <
                        statuses.IndexOf(PlaybackState.Completed));
            Assert.Equal(errorsAfterStop, errors.Count);
        }
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Direct_OldSessionLateSpeakAfterStop_DoesNotPublishCompleted()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedPlatformEngine();
        await using var playback = new DirectSpeechPlaybackEngine(engine, coordinator: coordinator);

        var statuses = new List<PlaybackState>();
        var sync = new object();
        playback.StatusChanged += (_, s) => { lock (sync) statuses.Add(s.State); };

        // El Speak directo termina con éxito DESPUÉS de cancelada la sesión
        // (Stop() del adaptador libera el callback nativo): no debe publicar
        // Completed de la generación detenida.
        engine.SpeakRelease = NewTcs();
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await engine.SpeakStarted.Task.WaitAsync(TestTimeout);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        await playback.StopAsync().WaitAsync(TestTimeout);

        lock (sync)
        {
            Assert.Contains(PlaybackState.Stopped, statuses);
            Assert.DoesNotContain(PlaybackState.Completed, statuses);
        }
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        engine.SpeakRelease = null;
        await playback.PlayAsync(new PlaybackRequest("tres cuatro", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        lock (sync)
            Assert.Single(statuses, s => s == PlaybackState.Completed);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task CancellationDuringSynthesis_TerminatesStoppedSilentlyAndReleasesLease()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedPlatformEngine
        {
            // La síntesis observa el token: cancelarla a mitad no reintenta.
            SynthesisGateObservesCancellation = true,
            SynthesisRelease = NewTcs()
        };
        var output = new GatedAudioOutput { BlockPlayback = false };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        var errors = new List<SpeechError>();
        var statuses = new List<PlaybackState>();
        var sync = new object();
        playback.ErrorOccurred += (_, e) => { lock (errors) errors.Add(e); };
        playback.StatusChanged += (_, s) => { lock (sync) statuses.Add(s.State); };

        using var cts = new CancellationTokenSource();
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1), cts.Token);
        await engine.SynthesisStarted.Task.WaitAsync(TestTimeout);

        cts.Cancel();
        try
        {
            await WaitForStateAsync(playback, PlaybackState.Stopped);
        }
        catch (TimeoutException)
        {
            lock (sync)
            {
                Assert.Fail($"Sin transición a Stopped; estado={playback.State}; " +
                            $"statuses=[{string.Join(", ", statuses)}]; intentos={engine.SynthesisAttempts}");
            }
            throw;
        }

        Assert.Equal(1, engine.SynthesisAttempts);
        Assert.Empty(errors);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task PermanentSynthesisFailure_EndsInErrorWithBoundedAttemptsAndReleasesLease()
    {
        var coordinator = new SpeechEngineCoordinator();
        // Equivale al fallo permanente de inicialización de un adaptador
        // (backend de Windows ausente, TTS de Android sin iniciar): debe
        // terminar en Error con intentos acotados, nunca en reintento infinito.
        var engine = new GatedPlatformEngine
        {
            SynthesisError = new InvalidOperationException("Motor nativo no disponible (inicialización fallida).")
        };
        var output = new GatedAudioOutput { BlockPlayback = false };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        var errors = new List<SpeechError>();
        playback.ErrorOccurred += (_, e) => { lock (errors) errors.Add(e); };

        await playback.PlayAsync(new PlaybackRequest("uno dos", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Error);

        Assert.InRange(engine.SynthesisAttempts, 1, 5);
        Assert.NotEmpty(errors);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // El motor no queda secuestrado: tras el fallo, el coordinador admite
        // una operación de voz inmediata.
        using var lease = await coordinator
            .AcquireVoiceOperationAsync(engine.Id, SpeechEngineVoiceAccess.WaitForPlayback)
            .WaitAsync(TestTimeout);
        Assert.NotNull(lease);
    }

    [Fact]
    public async Task VoiceOperationDuringPlayback_WaitsWithoutInterruptingAndHonoursCancellation()
    {
        var coordinator = new ObservingCoordinator();
        var engine = new GatedPlatformEngine();
        var output = new GatedAudioOutput { BlockPlayback = true };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await output.PlaybackStarted.Task.WaitAsync(TestTimeout);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        // Esperar (WaitForPlayback) no interrumpe la lectura: la tarea queda
        // pendiente mientras suena y la lectura sigue activa.
        using var cts = new CancellationTokenSource();
        var waiting = coordinator.AcquireVoiceOperationAsync(engine.Id,
            SpeechEngineVoiceAccess.WaitForPlayback, cts.Token);
        await coordinator.VoiceOperationRequested.Task.WaitAsync(TestTimeout);
        Assert.False(waiting.IsCompleted);
        Assert.DoesNotContain(playback.State,
            new[] { PlaybackState.Stopped, PlaybackState.Completed, PlaybackState.Error });

        // Cancelar la espera no toca la reserva de la reproducción.
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waiting.WaitAsync(TestTimeout));
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        // Cambiar de voz (FailIfPlaybackActive) se pospone sin tocar nada.
        await Assert.ThrowsAsync<SpeechEngineBusyException>(async () =>
        {
            using var lease = await coordinator.AcquireVoiceOperationAsync(engine.Id,
                SpeechEngineVoiceAccess.FailIfPlaybackActive, CancellationToken.None);
        });

        await playback.StopAsync().WaitAsync(TestTimeout);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // Ya detenida, la misma espera adquiere enseguida.
        using var acquired = await coordinator
            .AcquireVoiceOperationAsync(engine.Id, SpeechEngineVoiceAccess.WaitForPlayback)
            .WaitAsync(TestTimeout);
        Assert.NotNull(acquired);
    }

    private static TaskCompletionSource NewTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState target)
    {
        if (playback.State == target)
            return;

        var reached = NewTcs();
        EventHandler<PlaybackStatus> handler = (_, status) =>
        {
            if (status.State == target)
                reached.TrySetResult();
        };

        playback.StatusChanged += handler;
        try
        {
            if (playback.State == target)
                reached.TrySetResult();
            await reached.Task.WaitAsync(TestTimeout);
        }
        finally
        {
            playback.StatusChanged -= handler;
        }
    }

    /// <summary>Señala cuándo una operación de voz intenta adquirir el motor.</summary>
    private sealed class ObservingCoordinator : ISpeechEngineCoordinator
    {
        private readonly SpeechEngineCoordinator _inner = new();

        public TaskCompletionSource VoiceOperationRequested { get; } = NewTcs();

        public bool IsPlaybackActive(string engineId) => _inner.IsPlaybackActive(engineId);

        public Task<IDisposable> AcquirePlaybackAsync(string engineId, CancellationToken ct = default) =>
            _inner.AcquirePlaybackAsync(engineId, ct);

        public Task<IDisposable> AcquireVoiceOperationAsync(string engineId,
            SpeechEngineVoiceAccess access = SpeechEngineVoiceAccess.WaitForPlayback,
            CancellationToken ct = default)
        {
            VoiceOperationRequested.TrySetResult();
            return _inner.AcquireVoiceOperationAsync(engineId, access, ct);
        }
    }

    /// <summary>
    /// Doble con la semántica de un adaptador de plataforma: síntesis/lectura
    /// bloqueables con TCS y Stop() que libera el callback nativo en curso.
    /// </summary>
    private sealed class GatedPlatformEngine : ISpeechEngine
    {
        private readonly byte[] _wav = ValidWav();
        private int _synthesisAttempts;
        private volatile bool _synthesisRunning;
        private volatile bool _speakRunning;

        public string Id => "platform-fake";
        public string DisplayName => "Plataforma simulada";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId { get; private set; } = "v1";

        public int SynthesisAttempts => Volatile.Read(ref _synthesisAttempts);
        /// <summary>Si no es null, la síntesis espera aquí (salvo que observe la cancelación).</summary>
        public TaskCompletionSource? SynthesisRelease { get; set; }
        public bool SynthesisGateObservesCancellation { get; set; }
        public Exception? SynthesisError { get; set; }
        public TaskCompletionSource? SpeakRelease { get; set; }
        public TaskCompletionSource SynthesisStarted { get; } = NewTcs();
        public TaskCompletionSource SpeakStarted { get; } = NewTcs();

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<SpeechVoice>>(new[]
                { new SpeechVoice("v1", "Voz", "es-ES", "Voz", true, EngineId: Id, Platform: Platform) });
        }

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CurrentVoiceId = voiceId;
            return Task.CompletedTask;
        }

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _synthesisAttempts);
            SynthesisStarted.TrySetResult();
            _synthesisRunning = true;
            try
            {
                if (SynthesisError is not null)
                    throw SynthesisError;
                if (SynthesisRelease is not null)
                {
                    if (SynthesisGateObservesCancellation)
                        await SynthesisRelease.Task.WaitAsync(ct).ConfigureAwait(false);
                    else
                        await SynthesisRelease.Task.ConfigureAwait(false);
                }
            }
            finally
            {
                _synthesisRunning = false;
            }
            ct.ThrowIfCancellationRequested();
            return new MemoryStream(_wav, writable: false);
        }

        public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            SpeakStarted.TrySetResult();
            ct.ThrowIfCancellationRequested();
            _speakRunning = true;
            try
            {
                if (SpeakRelease is not null)
                    await SpeakRelease.Task.ConfigureAwait(false);
            }
            finally
            {
                _speakRunning = false;
            }
        }

        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }

        /// <summary>
        /// Como el Stop nativo: libera SOLO el callback en curso (con éxito
        /// tardío). Un Stop sin síntesis en curso (p. ej. el interno de
        /// PlayAsync) no debe liberar una síntesis futura.
        /// </summary>
        public void Stop()
        {
            if (_synthesisRunning)
                SynthesisRelease?.TrySetResult();
            if (_speakRunning)
                SpeakRelease?.TrySetResult();
        }

#pragma warning disable CS0067 // eventos del contrato no emitidos por el doble
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
#pragma warning restore CS0067

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static byte[] ValidWav(int samples = 16)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var dataSize = samples * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(8000 * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            for (var i = 0; i < samples; i++)
                writer.Write((short)(i % 2 == 0 ? 1000 : -1000));
            writer.Flush();
            return stream.ToArray();
        }
    }

    private sealed class GatedAudioOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private TaskCompletionSource? _release;
        private int _disposed;

        public bool BlockPlayback { get; set; }
        public TaskCompletionSource PlaybackStarted { get; } = NewTcs();
        public bool IsPlaying { get; private set; }
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.FromSeconds(1);

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            TaskCompletionSource release;
            lock (_sync)
            {
                release = NewTcs();
                _release = release;
                IsPlaying = true;
            }
            PlaybackStarted.TrySetResult();
            try
            {
                if (BlockPlayback)
                    await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_release, release))
                        _release = null;
                    IsPlaying = false;
                }
            }
        }

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct = default)
        {
            TaskCompletionSource? release;
            lock (_sync)
            {
                release = _release;
                _release = null;
                IsPlaying = false;
            }
            release?.TrySetResult();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return ValueTask.CompletedTask;
            return new ValueTask(StopAsync());
        }
    }
}
