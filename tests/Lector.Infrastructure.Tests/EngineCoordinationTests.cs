using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// Pruebas de coordinación real entre el catálogo de voces y el reproductor: usan
/// el mismo coordinador, el mismo motor falso y barreras (TCS) en lugar de esperas
/// arbitrarias. Cada espera tiene un límite amplio que solo existe para que un
/// interbloqueo falle en vez de colgar la suite.
/// </summary>
public class EngineCoordinationTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Coordinator_Sanity()
    {
        var coordinator = new SpeechEngineCoordinator();
        var lease = await coordinator.AcquirePlaybackAsync("x");
        Assert.True(coordinator.IsPlaybackActive("x"));
        lease.Dispose();
        Assert.False(coordinator.IsPlaybackActive("x"));
    }

    [Fact]
    public async Task Probe_WaitsForPlayback_AndRunsAfterStop()
    {
        using var store = NewStore();
        var coordinator = new ObservingCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        Assert.True(coordinator.IsPlaybackActive(engine.Id),
            $"reserva tras PlayAsync; estado={playback.State}");
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);
        Assert.True(coordinator.IsPlaybackActive(engine.Id),
            $"reserva tras síntesis; estado={playback.State}");

        var probe = manager.IsAvailableOfflineAsync(engine.Voice, engine);
        await coordinator.VoiceOperationRequested.Task.WaitAsync(TestTimeout);

        // La prueba no puede sintetizar mientras la lectura conserva la reserva.
        Assert.False(probe.IsCompleted);
        Assert.Equal(0, engine.ProbeSynthesisCount);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        // Detener libera la reserva aunque la prueba esté esperando: la lectura
        // termina y la comprobación de voz continúa sin quedar bloqueada.
        await playback.StopAsync();
        Assert.True(await probe.WaitAsync(TestTimeout));
        Assert.Equal(1, engine.ProbeSynthesisCount);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task PendingProbe_Cancellation_DoesNotSynthesizeOrHoldTheGate()
    {
        using var store = NewStore();
        var coordinator = new ObservingCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);

        using var cts = new CancellationTokenSource();
        var probe = manager.IsAvailableOfflineAsync(engine.Voice, engine, cts.Token);
        await coordinator.VoiceOperationRequested.Task.WaitAsync(TestTimeout);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => probe.WaitAsync(TestTimeout));
        Assert.Equal(0, engine.ProbeSynthesisCount);

        // La cancelación de la espera no deja ninguna compuerta tomada.
        await playback.StopAsync();
        Assert.True(await manager.IsAvailableOfflineAsync(engine.Voice, engine)
            .WaitAsync(TestTimeout));
        Assert.Equal(1, engine.ProbeSynthesisCount);
    }

    [Fact]
    public async Task VoiceChange_DuringPlayback_IsRejectedWithoutTouchingTheEngine()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);

        var voices = await manager.GetVoicesAsync();
        var availability = Assert.Single(voices);
        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);
        var selectionsBefore = engine.SelectionCalls;

        // La lectura ya capturó su voz: el cambio se pospone con una explicación,
        // no se espera a que acabe ni se altera el motor a mitad de frase.
        await Assert.ThrowsAsync<SpeechEngineBusyException>(() =>
            manager.SelectAvailableAsync(availability, requireVerified: true, persist: false,
                ct: CancellationToken.None));

        Assert.Equal(selectionsBefore, engine.SelectionCalls);
        Assert.Equal("v-user", engine.CurrentVoiceId);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        await playback.StopAsync();
        await manager.SelectAvailableAsync(availability, requireVerified: true, persist: false);

        // Sin lectura activa, la misma operación sí se aplica.
        Assert.Equal("v-shared", engine.CurrentVoiceId);
    }

    [Fact]
    public async Task ProbeException_ReleasesTheLease_AndPlaybackCanStart()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared") { ThrowOnProbe = true };
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);

        var voice = Assert.Single(await manager.GetVoicesAsync());
        Assert.False(voice.IsAvailableOffline);
        Assert.Equal(1, engine.ProbeSynthesisCount);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // La excepción de la prueba no puede dejar la reserva tomada: una lectura
        // posterior arranca con normalidad.
        engine.ThrowOnProbe = false;
        var output = new BlockingAudioOutput { BlockPlayback = false };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        Assert.Equal(1, engine.PlaybackSynthesisCount);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task AudioGenerationException_ReleasesTheLease_AndCatalogRemainsUsable()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared") { ThrowOnPlayback = true };
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var output = new BlockingAudioOutput { BlockPlayback = false };
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Error);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // La lectura falló generando audio, pero el motor no queda secuestrado:
        // una prueba de voz vuelve a adquirir la reserva y sintetiza.
        engine.ThrowOnPlayback = false;
        Assert.True(await manager.IsAvailableOfflineAsync(engine.Voice, engine)
            .WaitAsync(TestTimeout));
        Assert.Equal(1, engine.ProbeSynthesisCount);
    }

    [Fact]
    public async Task NewSessionAfterStop_AcquiresAFreshLease()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);

        await playback.PlayAsync(new PlaybackRequest("uno dos", MaxFragmentLength: 60));
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);
        await playback.StopAsync();
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        // La segunda sesión no hereda ni libera por error la reserva de la primera.
        output.BlockPlayback = false;
        await playback.PlayAsync(new PlaybackRequest("tres cuatro", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        Assert.Equal(2, engine.PlaybackSynthesisCount);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
        Assert.True(await manager.IsAvailableOfflineAsync(engine.Voice, engine)
            .WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task DirectPlayback_HoldsTheLease_DuringTheReading()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared")
        {
            SpeakGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task
        };
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var availability = Assert.Single(await manager.GetVoicesAsync());

        await using var playback = new DirectSpeechPlaybackEngine(engine, coordinator: coordinator);
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await engine.SpeakStarted.Task.WaitAsync(TestTimeout);

        Assert.True(coordinator.IsPlaybackActive(engine.Id));
        await Assert.ThrowsAsync<SpeechEngineBusyException>(() =>
            manager.SelectAvailableAsync(availability, requireVerified: true, persist: false));

        await playback.StopAsync();
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
        await manager.SelectAvailableAsync(availability, requireVerified: true, persist: false);
        Assert.Equal("v-shared", engine.CurrentVoiceId);
    }

    [Fact]
    public async Task SimultaneousProbes_SameEngine_SynthesizeOnce()
    {
        using var store = NewStore();
        var coordinator = new ObservingCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.ProbeSynthesisGate = gate.Task;

        var first = manager.IsAvailableOfflineAsync(engine.Voice, engine);
        await engine.ProbeSynthesisStarted.Task.WaitAsync(TestTimeout);

        // La segunda comprobación llega mientras la primera sintetiza: debe
        // esperar la compuerta y reutilizar el resultado cacheado, sin duplicar
        // la síntesis ni tocar la voz dos veces.
        var second = manager.IsAvailableOfflineAsync(engine.Voice, engine);
        await coordinator.SecondVoiceOperationRequested.Task.WaitAsync(TestTimeout);

        Assert.Equal(1, engine.ProbeSynthesisCount);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        gate.SetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(TestTimeout);
        Assert.All(results, result => Assert.True(result));
        Assert.Equal(1, engine.ProbeSynthesisCount);
    }

    [Fact]
    public async Task Probes_OnDifferentEngines_RunConcurrently()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var first = new CoordinatedEngine("a");
        var second = new CoordinatedEngine("b");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(first);
        manager.RegisterEngine(second);

        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.ProbeSynthesisGate = firstGate.Task;
        second.ProbeSynthesisGate = secondGate.Task;

        var firstProbe = manager.IsAvailableOfflineAsync(first.Voice, first);
        await first.ProbeSynthesisStarted.Task.WaitAsync(TestTimeout);
        var secondProbe = manager.IsAvailableOfflineAsync(second.Voice, second);
        await second.ProbeSynthesisStarted.Task.WaitAsync(TestTimeout);

        // La coordinación es por motor: la prueba bloqueada de «a» no impide que
        // «b» sintetice. Un lock global habría hecho fallar esta espera.
        Assert.Equal(1, first.ProbeSynthesisCount);
        Assert.Equal(1, second.ProbeSynthesisCount);

        firstGate.SetResult();
        secondGate.SetResult();
        var results = await Task.WhenAll(firstProbe, secondProbe).WaitAsync(TestTimeout);
        Assert.All(results, result => Assert.True(result));
    }

    [Fact]
    public async Task SelectDefault_DuringPlayback_IsRejectedPromptly_WithoutEnumeratingOrMutating()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var availability = Assert.Single(await manager.GetVoicesAsync());

        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);
        var selectionsBefore = engine.SelectionCalls;

        // Antes, SelectDefaultAsync enumeraba primero (esperando la reserva de
        // la lectura) y solo después descubría el conflicto: el llamador quedaba
        // bloqueado durante toda la reproducción. Ahora se pospone enseguida,
        // sin enumerar de nuevo ni tocar el motor.
        await Assert.ThrowsAsync<SpeechEngineBusyException>(() =>
            manager.SelectDefaultAsync(availability.Voice.Id, requireVerified: true,
                CancellationToken.None));

        Assert.Equal(selectionsBefore, engine.SelectionCalls);
        Assert.Equal("v-user", engine.CurrentVoiceId);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        await playback.StopAsync();
        await manager.SelectDefaultAsync(availability.Voice.Id, requireVerified: true);

        Assert.Equal("v-shared", engine.CurrentVoiceId);
        Assert.Equal(availability.Voice.Id, manager.DefaultVoiceId);
    }

    [Fact]
    public async Task SelectVoice_CancelledWhileProbeHoldsEngine_DoesNotMutateOrPersist()
    {
        using var store = NewStore();
        var coordinator = new ObservingCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var availability = Assert.Single(await manager.GetVoicesAsync());

        // Una verificación manual mantiene la reserva del motor sintetizando.
        manager.InvalidateVerification(engine.Id);
        engine.SetRate(1.7);
        engine.RearmProbeSynthesisStarted();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.ProbeSynthesisGate = gate.Task;
        var probe = manager.IsAvailableOfflineAsync(engine.Voice, engine);
        await engine.ProbeSynthesisStarted.Task.WaitAsync(TestTimeout);
        var selectionsBefore = engine.SelectionCalls;

        coordinator.RearmSignals();
        using var selectCts = new CancellationTokenSource();
        var select = manager.SelectAvailableAsync(availability, requireVerified: true,
            persist: true, selectCts.Token);
        await coordinator.VoiceOperationRequested.Task.WaitAsync(TestTimeout);
        selectCts.Cancel();

        // La selección estaba esperando la reserva de la prueba: cancelarla no
        // aplica la voz ni la persiste, y la prueba sigue su curso intacta.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => select.WaitAsync(TestTimeout));
        Assert.Equal(selectionsBefore, engine.SelectionCalls);
        Assert.Null(manager.DefaultVoiceId);
        Assert.False(probe.IsCompleted);

        gate.SetResult();
        Assert.True(await probe.WaitAsync(TestTimeout));
        Assert.Equal("v-user", engine.CurrentVoiceId);
        Assert.Equal(1.7, engine.Rate);

        engine.ProbeSynthesisGate = null;
        await manager.SelectAvailableAsync(availability, requireVerified: true, persist: true);
        Assert.Equal("v-shared", engine.CurrentVoiceId);
        Assert.Equal(availability.Voice.Id, manager.DefaultVoiceId);
    }

    [Fact]
    public async Task Probe_CancelledDuringSynthesis_RestoresStateAndReleasesEngine()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        _ = Assert.Single(await manager.GetVoicesAsync());

        engine.SetRate(1.7);
        engine.SetVolume(0.4);
        engine.SetPitch(1.3);
        manager.InvalidateVerification(engine.Id);
        engine.RearmProbeSynthesisStarted();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.ProbeSynthesisGate = gate.Task;
        var probesBefore = engine.ProbeSynthesisCount;

        using var cts = new CancellationTokenSource();
        var probe = manager.IsAvailableOfflineAsync(engine.Voice, engine, cts.Token);
        await engine.ProbeSynthesisStarted.Task.WaitAsync(TestTimeout);
        Assert.Equal("v-shared", engine.CurrentVoiceId);

        // Cancelar a mitad de la síntesis de prueba (no esperando la reserva):
        // la excepción se propaga, pero el estado previo se restaura con un
        // token propio y la reserva queda libre para la siguiente operación.
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => probe.WaitAsync(TestTimeout));

        Assert.Equal(probesBefore + 1, engine.ProbeSynthesisCount);
        Assert.Equal("v-user", engine.CurrentVoiceId);
        Assert.Equal(1.7, engine.Rate);
        Assert.Equal(0.4, engine.Volume);
        Assert.Equal(1.3, engine.Pitch);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        gate.SetResult();
        engine.ProbeSynthesisGate = null;
        Assert.True(await manager.IsAvailableOfflineAsync(engine.Voice, engine)
            .WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task ApplyProfile_DuringPlayback_RejectedWithoutMutatingEngine_ThenAppliesAfterStop()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var engine = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(engine);
        var availability = Assert.Single(await manager.GetVoicesAsync());
        var profile = new VoiceProfile("p1", "Perfil prueba", availability.Voice.Id,
            engine.Id, 1.5, 0.5, 1.2);
        // El perfil debe estar guardado para que GetActiveProfile pueda resolverlo:
        // aplicar solo marca el activo, no persiste el perfil en sí.
        manager.SaveProfile(profile);

        var output = new BlockingAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, coordinator: coordinator);
        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60,
            PrefetchFragments: 1));
        await engine.PlaybackSynthesisStarted.Task.WaitAsync(TestTimeout);
        var selectionsBefore = engine.SelectionCalls;

        await Assert.ThrowsAsync<SpeechEngineBusyException>(() =>
            manager.ApplyProfileAsync(profile));

        Assert.Equal(selectionsBefore, engine.SelectionCalls);
        Assert.Equal("v-user", engine.CurrentVoiceId);
        Assert.Equal(1.0, engine.Rate);
        Assert.Null(manager.GetActiveProfile());

        await playback.StopAsync();
        await manager.ApplyProfileAsync(profile);

        Assert.Equal("v-shared", engine.CurrentVoiceId);
        Assert.Equal(1.5, engine.Rate);
        Assert.Equal(0.5, engine.Volume);
        Assert.Equal(1.2, engine.Pitch);
        Assert.Equal("p1", manager.GetActiveProfile()?.Id);
    }

    [Fact]
    public async Task BrokenEngineEnumeration_DoesNotHideHealthyEngineOrHoldLease()
    {
        using var store = NewStore();
        var coordinator = new SpeechEngineCoordinator();
        var broken = new CoordinatedEngine("broken") { ThrowOnEnumerate = true };
        var healthy = new CoordinatedEngine("shared");
        var manager = new VoiceManager(store, coordinator: coordinator);
        manager.RegisterEngine(broken);
        manager.RegisterEngine(healthy);

        var errors = new List<SpeechError>();
        manager.ErrorOccurred += (_, error) => { lock (errors) errors.Add(error); };

        // Un motor que no inicializa al enumerar (init fallido del adaptador,
        // p. ej. el TTS de Android o el backend de Windows) se informa y no
        // oculta las voces del motor sano ni deja su reserva tomada.
        var voices = await manager.GetVoicesAsync().WaitAsync(TestTimeout);
        var availability = Assert.Single(voices);
        Assert.Equal("shared", availability.EngineId);
        Assert.False(coordinator.IsPlaybackActive("broken"));
        lock (errors)
            Assert.Contains(errors, error => error.EngineId == "broken");

        Assert.True(await manager.IsAvailableOfflineAsync(healthy.Voice, healthy)
            .WaitAsync(TestTimeout));
    }

    private static LocalStore NewStore() =>
        new(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState target)
    {
        if (playback.State == target)
            return;

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
        private int _voiceRequests;

        public TaskCompletionSource VoiceOperationRequested { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondVoiceOperationRequested { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Reinicia las señales para observar una fase posterior de la misma prueba.</summary>
        public void RearmSignals()
        {
            Volatile.Write(ref _voiceRequests, 0);
            VoiceOperationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            SecondVoiceOperationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public bool IsPlaybackActive(string engineId) => _inner.IsPlaybackActive(engineId);

        public Task<IDisposable> AcquirePlaybackAsync(string engineId, CancellationToken ct = default) =>
            _inner.AcquirePlaybackAsync(engineId, ct);

        public Task<IDisposable> AcquireVoiceOperationAsync(string engineId,
            SpeechEngineVoiceAccess access = SpeechEngineVoiceAccess.WaitForPlayback,
            CancellationToken ct = default)
        {
            var count = Interlocked.Increment(ref _voiceRequests);
            VoiceOperationRequested.TrySetResult();
            if (count >= 2)
                SecondVoiceOperationRequested.TrySetResult();
            return _inner.AcquireVoiceOperationAsync(engineId, access, ct);
        }
    }

    private sealed class CoordinatedEngine : ISpeechEngine, ISpeechEngineStateKeeper
    {
        private readonly byte[] _wav = ValidWav();
        private int _activeSynthesis;
        private int _probeSynthesisCount;
        private int _playbackSynthesisCount;
        private int _selectionCalls;

        public CoordinatedEngine(string id) => Id = id;

        public string Id { get; }
        public string DisplayName => $"Motor {Id}";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId { get; private set; } = "v-user";
        public double Rate { get; private set; } = 1.0;
        public double Volume { get; private set; } = 1.0;
        public double Pitch { get; private set; } = 1.0;
        public int ProbeSynthesisCount => Volatile.Read(ref _probeSynthesisCount);
        public int PlaybackSynthesisCount => Volatile.Read(ref _playbackSynthesisCount);
        public int SelectionCalls => Volatile.Read(ref _selectionCalls);
        public int MaxConcurrentSynthesis { get; private set; }
        public bool ThrowOnProbe { get; set; }
        public bool ThrowOnPlayback { get; set; }
        /// <summary>Simula un fallo de inicialización al enumerar (p. ej. TTS sin arrancar).</summary>
        public bool ThrowOnEnumerate { get; set; }
        public Task? ProbeSynthesisGate { get; set; }
        public Task? SpeakGate { get; set; }
        public TaskCompletionSource ProbeSynthesisStarted { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Permite esperar la síntesis de prueba de una fase posterior.</summary>
        public void RearmProbeSynthesisStarted() =>
            ProbeSynthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PlaybackSynthesisStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SpeakStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SpeechVoice Voice => new($"v-{Id}", $"Voz {Id}", "es-ES", $"Voz {Id}", true,
            EngineId: Id, Platform: "Prueba", IsInstalled: true, IsDownloaded: true,
            RequiresInternet: false);

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (ThrowOnEnumerate)
                throw new InvalidOperationException("Fallo simulado de inicialización al enumerar voces.");
            return Task.FromResult<IReadOnlyList<SpeechVoice>>(new[] { Voice });
        }

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _selectionCalls);
            CurrentVoiceId = voiceId;
            return Task.CompletedTask;
        }

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var active = Interlocked.Increment(ref _activeSynthesis);
            MaxConcurrentSynthesis = Math.Max(MaxConcurrentSynthesis, active);
            try
            {
                if (string.Equals(request.Text, "hola", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _probeSynthesisCount);
                    ProbeSynthesisStarted.TrySetResult();
                    if (ThrowOnProbe)
                        throw new InvalidOperationException("Fallo simulado de la prueba de voz.");
                    if (ProbeSynthesisGate is not null)
                        await ProbeSynthesisGate.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    Interlocked.Increment(ref _playbackSynthesisCount);
                    PlaybackSynthesisStarted.TrySetResult();
                    if (ThrowOnPlayback)
                        throw new InvalidOperationException("Fallo simulado de generación de audio.");
                }

                ct.ThrowIfCancellationRequested();
                return new MemoryStream(_wav, writable: false);
            }
            finally
            {
                Interlocked.Decrement(ref _activeSynthesis);
            }
        }

        public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            SpeakStarted.TrySetResult();
            if (SpeakGate is not null)
                await SpeakGate.WaitAsync(ct).ConfigureAwait(false);
        }

        public void SetRate(double rate) => Rate = Math.Clamp(rate, 0.1, 5.0);
        public void SetVolume(double volume) => Volume = Math.Clamp(volume, 0, 1);
        public void SetPitch(double pitch) => Pitch = Math.Clamp(pitch, 0, 2);
        public void Stop() { }

        public SpeechEngineState CaptureState() => new(CurrentVoiceId, Rate, Volume, Pitch);

        public Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CurrentVoiceId = state.VoiceId;
            Rate = state.Rate;
            Volume = state.Volume;
            Pitch = state.Pitch;
            return Task.CompletedTask;
        }

#pragma warning disable CS0067 // eventos exigidos por el contrato y no usados aquí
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

    private sealed class BlockingAudioOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private TaskCompletionSource? _release;
        private int _played;
        private int _stopCalls;

        public bool BlockPlayback { get; set; } = true;
        public TaskCompletionSource PlaybackStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsPlaying { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);
        public int StopCalls => Volatile.Read(ref _stopCalls);
        public int PlayedCount => Volatile.Read(ref _played);

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _played);
            TaskCompletionSource release;
            lock (_sync)
            {
                // Una compuerta nueva por fragmento: el Stop inicial del motor
                // no debe liberar la reproducción que aún no ha empezado.
                release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    Position = Duration;
                }
            }
        }

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _stopCalls);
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

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
