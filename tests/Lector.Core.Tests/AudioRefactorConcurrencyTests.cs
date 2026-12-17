using System.Diagnostics;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Core.Tests;

/// <summary>
/// Pruebas de concurrencia del refactor de audio (PROMPT 3, Core): identidad de
/// sesión (<see cref="PlaybackSessionHandle"/>), cancelación en síntesis/vía
/// llamador, eventos tardíos tras stop, backpressure con consumidor bloqueado y
/// liberación de recursos. Sincronización por TaskCompletionSource/señales;
/// los únicos temporizadores son guardas de timeout de aserción, nunca la
/// sincronización entre productor y consumidor. Todo es simulado: ninguna
/// cifra de estas pruebas describe audio en dispositivo real.
/// </summary>
public class AudioRefactorConcurrencyTests
{
    private readonly ITestOutputHelper _output;

    public AudioRefactorConcurrencyTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task SessionHandle_ReleasesLeaseAndLifetimeExactlyOnce()
    {
        var coordinator = new SpeechEngineCoordinator();
        var lease = await coordinator.AcquirePlaybackAsync("fake")
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsPlaybackActive("fake"));

        using var cts = new CancellationTokenSource();
        var handle = new PlaybackSessionHandle(7, cts, lease);

        handle.Cancel();
        // Segunda vuelta completa: ni lanza ni sobre-libera la compuerta.
        handle.DisposeLifetime();
        handle.DisposeLifetime();
        handle.ReleaseLease();
        handle.ReleaseLease();
        handle.Cancel();

        Assert.True(handle.Token.IsCancellationRequested);
        Assert.False(coordinator.IsPlaybackActive("fake"));

        // La compuerta quedó libre exactamente una vez: se puede reservar de nuevo.
        var lease2 = await coordinator.AcquirePlaybackAsync("fake")
            .WaitAsync(TimeSpan.FromSeconds(5));
        lease2.Dispose();
    }

    [Fact]
    public async Task SessionHandle_LateReleaseOfOldSessionDoesNotTouchNewSession()
    {
        var coordinator = new SpeechEngineCoordinator();
        using var oldCts = new CancellationTokenSource();
        using var newCts = new CancellationTokenSource();

        var oldLease = await coordinator.AcquirePlaybackAsync("fake")
            .WaitAsync(TimeSpan.FromSeconds(5));
        var oldHandle = new PlaybackSessionHandle(1, oldCts, oldLease);
        oldHandle.DisposeLifetime();
        oldHandle.ReleaseLease();

        var newLease = await coordinator.AcquirePlaybackAsync("fake")
            .WaitAsync(TimeSpan.FromSeconds(5));
        var newHandle = new PlaybackSessionHandle(2, newCts, newLease);

        // El finally tardío de la sesión vieja (y hasta un Stop repetido):
        // solo puede tocar lo suyo; la reserva y el token nuevos siguen vivos.
        oldHandle.Cancel();
        oldHandle.DisposeLifetime();
        oldHandle.ReleaseLease();

        Assert.False(newHandle.Token.IsCancellationRequested);
        Assert.True(coordinator.IsPlaybackActive("fake"));

        newHandle.Cancel();
        newHandle.DisposeLifetime();
        newHandle.ReleaseLease();
        Assert.False(coordinator.IsPlaybackActive("fake"));
    }

    [Fact]
    public async Task Buffered_CallerCancellationDuringSynthesis_StopsAndReleasesEverything()
    {
        var coordinator = new SpeechEngineCoordinator();
        var releaseSynthesis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new GatedSpeechEngine
        {
            SynthesisGate = ct => releaseSynthesis.Task.WaitAsync(ct)
        };
        var output = new GatedAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output, null, coordinator);
        using var caller = new CancellationTokenSource();

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("fragmento", 120)), MaxFragmentLength: 60), caller.Token);
        await engine.FirstSynthesisStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        var stopwatch = Stopwatch.StartNew();
        caller.Cancel();
        await WaitForStatusAsync(playback, PlaybackState.Stopped);
        stopwatch.Stop();
        _output.WriteLine(
            $"[simulado] cancelación del llamador durante síntesis -> Stopped en {stopwatch.ElapsedMilliseconds} ms");

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.True(engine.StopCalls >= 1,
            "La limpieza de la sesión abortada debe detener también el motor nativo.");
        Assert.False(coordinator.IsPlaybackActive(engine.Id),
            "La reserva del motor debe liberarse al terminar la sesión.");
        Assert.Equal(engine.SynthesisCount, engine.DisposedStreams);
    }

    [Fact]
    public async Task Buffered_StopDuringBlockedPlayback_NoLatePlayingEventsAndNewSessionClean()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedSpeechEngine();
        var releasePlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new GatedAudioOutput { BlockFirstPlayRelease = releasePlay };
        var playback = new SpeechPlaybackEngine(engine, output, null, coordinator);
        var states = new List<PlaybackState>();
        EventHandler<PlaybackStatus> observe = (_, s) =>
        {
            lock (states) states.Add(s.State);
        };
        playback.StatusChanged += observe;

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("textoAntiguo", 120)), MaxFragmentLength: 60));
        await output.FirstPlayStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        await playback.StopAsync();
        stopwatch.Stop();
        _output.WriteLine($"[simulado] stop con reproducción bloqueada: {stopwatch.ElapsedMilliseconds} ms");

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
        Assert.True(engine.SynthesisCount == engine.DisposedStreams,
            $"Streams creados={engine.SynthesisCount}, liberados={engine.DisposedStreams}: " +
            "todo stream (también los pregenerados) debe liberarse tras el stop.");

        lock (states)
        {
            var stoppedAt = states.IndexOf(PlaybackState.Stopped);
            Assert.True(stoppedAt >= 0, $"Estados observados: {string.Join(",", states)}");
            Assert.DoesNotContain(states.Skip(stoppedAt + 1), s => s == PlaybackState.Playing);
        }

        // Sesión nueva tras el stop: completa sin filtrar eventos ni fragmentos viejos.
        var playCountAtStop = output.PlayedSnapshot().Length;
        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("textoNuevo", 30)), MaxFragmentLength: 60));
        await WaitForStatusAsync(playback, PlaybackState.Completed);
        playback.StatusChanged -= observe;

        var played = output.PlayedSnapshot();
        Assert.All(played.Skip(playCountAtStop), item => Assert.Contains("textoNuevo", item));
        Assert.Equal(engine.SynthesisCount, engine.DisposedStreams);
    }

    [Fact]
    public async Task Buffered_BlockedConsumer_BoundsSynthesisAndStopIsPrompt()
    {
        var engine = new GatedSpeechEngine();
        var releasePlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new GatedAudioOutput { BlockFirstPlayRelease = releasePlay };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Repeat("fragmento", 600));
        var totalSegments = new LinguisticSegmenter().Segment(text, 60).Count;
        Assert.True(totalSegments > 20, $"segmentos={totalSegments}");

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await output.FirstPlayStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Con el primer fragmento sonando (bloqueado) y sin ninguna reproducción
        // registrada aún, el objetivo adaptativo no puede haber subido de 2:
        // el productor solo puede tener 1 en reproducción + 2 en cola = 3.
        // La señal llega al sintetizar el 3º; a partir de ahí el productor
        // espera capacidad y no sintetiza más hasta que el consumidor avance.
        await engine.ThirdSynthesis.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        await playback.StopAsync();
        stopwatch.Stop();

        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        _output.WriteLine(
            $"[simulado] documento de {totalSegments} fragmentos con consumidor bloqueado: " +
            $"síntesis={engine.SynthesisCount}, picoCola={metrics.PrefetchPeak}, " +
            $"stop={stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(3, engine.SynthesisCount);
        Assert.True(metrics.PrefetchPeak <= 3, $"picoCola={metrics.PrefetchPeak}");
        Assert.Equal(engine.SynthesisCount, engine.DisposedStreams);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"stop={stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Buffered_SynthesisAlwaysFails_RetriesAreBoundedAndLeaseReleased()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedSpeechEngine
        {
            FailureFor = _ => new InvalidOperationException("fallo simulado permanente de síntesis")
        };
        var playback = new SpeechPlaybackEngine(engine, new GatedAudioOutput(), null, coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 900));
        await WaitForStatusAsync(playback, PlaybackState.Error);

        // 1 intento + 2 reintentos (MaxSynthesisRetries=2): acotado, nunca infinito.
        Assert.Equal(3, engine.SynthesisAttempts);
        Assert.Equal(0, engine.SynthesisCount);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Buffered_OutputAlwaysFails_EndsInErrorAndReleasesStreams()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedSpeechEngine();
        var output = new GatedAudioOutput { ThrowOnPlay = true };
        var playback = new SpeechPlaybackEngine(engine, output, null, coordinator);

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("fragmento", 60)), MaxFragmentLength: 60));
        await WaitForStatusAsync(playback, PlaybackState.Error);

        Assert.Empty(output.PlayedSnapshot());
        Assert.Equal(engine.SynthesisCount, engine.DisposedStreams);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Direct_StopDuringBlockedSpeak_NoLatePlayingAndLeaseReleased()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedDirectEngine();
        var playback = new DirectSpeechPlaybackEngine(engine, null, coordinator);
        var states = new List<PlaybackState>();
        EventHandler<PlaybackStatus> observe = (_, s) =>
        {
            lock (states) states.Add(s.State);
        };
        playback.StatusChanged += observe;

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("palabra", 60)), MaxFragmentLength: 60));
        await engine.FirstSpeakStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        await playback.StopAsync();

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
        lock (states)
        {
            var stoppedAt = states.IndexOf(PlaybackState.Stopped);
            Assert.True(stoppedAt >= 0, $"Estados observados: {string.Join(",", states)}");
            Assert.DoesNotContain(states.Skip(stoppedAt + 1), s => s == PlaybackState.Playing);
        }

        // La sesión siguiente habla con normalidad (los fragmentos siguientes
        // del motor simulado no se bloquean).
        await playback.PlayAsync(new PlaybackRequest("hola mundo", MaxFragmentLength: 900));
        await WaitForStatusAsync(playback, PlaybackState.Completed);
        playback.StatusChanged -= observe;
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Direct_CallerCancellationDuringSpeak_ThenStopAndDisposeAreIdempotent()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedDirectEngine();
        var playback = new DirectSpeechPlaybackEngine(engine, null, coordinator);
        using var caller = new CancellationTokenSource();

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("palabra", 60)), MaxFragmentLength: 60), caller.Token);
        await engine.FirstSpeakStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        caller.Cancel();
        await WaitForStatusAsync(playback, PlaybackState.Stopped);

        // Stop repetido y Dispose repetido: sin excepción, sin doble liberación.
        await playback.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await playback.DisposeAsync();
        await playback.DisposeAsync();

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Direct_PublishedStatusesCarrySessionGeneration()
    {
        // Integración: cada PlaybackStatus publicado lleva la generación de su
        // sesión (>0) y la siguiente sesión publica una generación mayor.
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedDirectEngine();
        var playback = new DirectSpeechPlaybackEngine(engine, null, coordinator);
        var generations = new List<long>();
        EventHandler<PlaybackStatus> observe = (_, s) =>
        {
            lock (generations) generations.Add(s.SessionGeneration);
        };
        playback.StatusChanged += observe;
        try
        {
            await playback.PlayAsync(new PlaybackRequest("hola mundo", MaxFragmentLength: 900));
            // El doble bloquea su primer Speak hasta liberarlo: sin esta señal
            // la sesión nunca llega a Completed (no es el motor, es el doble).
            await engine.FirstSpeakStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            engine.ReleaseFirstSpeak.TrySetResult();
            await WaitForStatusAsync(playback, PlaybackState.Completed);

            long[] snapshot;
            lock (generations) snapshot = generations.ToArray();
            Assert.NotEmpty(snapshot);
            Assert.All(snapshot, g => Assert.True(g >= 1, "Todo estado publicado lleva su sesión."));
            Assert.All(snapshot, g => Assert.Equal(snapshot[0], g));
            Assert.Equal(snapshot[0], playback.CurrentStatus.SessionGeneration);

            await playback.PlayAsync(new PlaybackRequest("hola mundo", MaxFragmentLength: 900));
            await WaitForStatusAsync(playback, PlaybackState.Completed);
            Assert.True(playback.CurrentStatus.SessionGeneration > snapshot[0],
                "La sesión siguiente debe publicar una generación mayor.");
        }
        finally
        {
            playback.StatusChanged -= observe;
        }
    }

    [Fact]
    public async Task Buffered_PublishedStatusesCarrySessionGeneration()
    {
        // Integración: el motor con búfer también publica la generación de la
        // sesión en RaiseStatus y en CurrentStatus (los estados previos a la
        // primera sesión pueden llevar 0; los de la sesión, siempre la misma).
        var coordinator = new SpeechEngineCoordinator();
        var engine = new GatedSpeechEngine();
        var output = new GatedAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output, null, coordinator);
        var generations = new List<long>();
        EventHandler<PlaybackStatus> observe = (_, s) =>
        {
            lock (generations) generations.Add(s.SessionGeneration);
        };
        playback.StatusChanged += observe;
        try
        {
            await playback.PlayAsync(new PlaybackRequest("hola mundo", MaxFragmentLength: 900));
            await WaitForStatusAsync(playback, PlaybackState.Completed);

            long[] snapshot;
            lock (generations) snapshot = generations.ToArray();
            Assert.NotEmpty(snapshot);
            var positives = snapshot.Where(g => g > 0).ToArray();
            Assert.NotEmpty(positives);
            Assert.All(positives, g => Assert.Equal(positives[0], g));
            Assert.Equal(positives[0], playback.CurrentStatus.SessionGeneration);
        }
        finally
        {
            playback.StatusChanged -= observe;
        }
    }

    private static async Task WaitForStatusAsync(ISpeechPlaybackEngine playback, PlaybackState state)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<PlaybackStatus> handler = (_, _) =>
        {
            if (playback.State == state)
                reached.TrySetResult();
        };
        playback.StatusChanged += handler;
        try
        {
            if (playback.State == state)
                reached.TrySetResult();
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            playback.StatusChanged -= handler;
        }
    }

#pragma warning disable CS0067 // eventos del contrato no consumidos por los dobles
    private sealed class GatedSpeechEngine : ISpeechEngine
    {
        private int _synthesisAttempts;
        private int _synthesisCount;
        private int _disposedStreams;
        private int _stopCalls;

        public readonly TaskCompletionSource FirstSynthesisStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ThirdSynthesis =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<CancellationToken, Task>? SynthesisGate { get; set; }
        public Func<string, Exception?>? FailureFor { get; set; }

        public string Id => "gated";
        public string DisplayName => "Motor simulado con compuertas";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;
        public int SynthesisAttempts => Volatile.Read(ref _synthesisAttempts);
        public int SynthesisCount => Volatile.Read(ref _synthesisCount);
        public int DisposedStreams => Volatile.Read(ref _disposedStreams);
        public int StopCalls => Volatile.Read(ref _stopCalls);

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var attempt = Interlocked.Increment(ref _synthesisAttempts);
            if (attempt == 1)
                FirstSynthesisStarted.TrySetResult();
            if (SynthesisGate is not null)
                await SynthesisGate(ct).ConfigureAwait(false);
            if (FailureFor?.Invoke(request.Text) is { } failure)
                throw failure;

            var index = Interlocked.Increment(ref _synthesisCount);
            if (index == 3)
                ThirdSynthesis.TrySetResult();
            return new TrackingStream(
                Encoding.UTF8.GetBytes($"WAV:{request.Text}"),
                () => Interlocked.Increment(ref _disposedStreams));
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() => Interlocked.Increment(ref _stopCalls);
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class GatedAudioOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private readonly List<string> _played = new();
        private int _playCalls;

        public readonly TaskCompletionSource FirstPlayStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Si se fija, la PRIMERA reproducción espera a esta señal (con el token).</summary>
        public TaskCompletionSource? BlockFirstPlayRelease { get; set; }
        public bool ThrowOnPlay { get; set; }

        public bool IsPlaying { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);

        public string[] PlayedSnapshot()
        {
            lock (_sync) return _played.ToArray();
        }

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            string text;
            using (var reader = new StreamReader(audio, Encoding.UTF8, leaveOpen: true))
                text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

            if (ThrowOnPlay)
                throw new InvalidOperationException("Fallo simulado de salida.");

            var call = Interlocked.Increment(ref _playCalls);
            lock (_sync)
            {
                _played.Add(text);
                IsPlaying = true;
            }
            FirstPlayStarted.TrySetResult();

            try
            {
                if (BlockFirstPlayRelease is { } release && call == 1)
                    await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync) IsPlaying = false;
            }
        }

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default)
        {
            lock (_sync) IsPlaying = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class GatedDirectEngine : ISpeechEngine
    {
        private int _speakCalls;
        private int _stopCalls;
        private int _firstSpeakInProgress;

        public readonly TaskCompletionSource FirstSpeakStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseFirstSpeak =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "gated-direct";
        public string DisplayName => "Motor directo simulado con compuertas";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;
        public int StopCalls => Volatile.Read(ref _stopCalls);

        public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var call = Interlocked.Increment(ref _speakCalls);
            if (call == 1)
            {
                // Stop() solo libera si ya hay un Speak en curso: el PlayAsync
                // del motor llama a Stop() sobre la sesión anterior ANTES de
                // este primer Speak, y no debe desbloquearlo por adelantado.
                Volatile.Write(ref _firstSpeakInProgress, 1);
                FirstSpeakStarted.TrySetResult();
                await ReleaseFirstSpeak.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}")));
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }

        public void Stop()
        {
            Interlocked.Increment(ref _stopCalls);
            if (Volatile.Read(ref _firstSpeakInProgress) != 0)
                ReleaseFirstSpeak.TrySetResult();
        }

        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TrackingStream : MemoryStream
    {
        private readonly Action _onDispose;

        public TrackingStream(byte[] buffer, Action onDispose) : base(buffer, writable: false) =>
            _onDispose = onDispose;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _onDispose();
            base.Dispose(disposing);
        }
    }
#pragma warning restore CS0067
}
