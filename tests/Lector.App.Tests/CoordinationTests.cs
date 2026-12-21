using Lector.Presentation.Coordination;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class ReaderSettingsCoordinatorTests
{
    [Fact]
    public void Load_ClampsAndDiscardsUnknownOptions()
    {
        var store = new FakePreferences();
        store.Seed("ReadingRate", 99.0);
        store.Seed("ReadingVolume", -1.0);
        store.Seed("ReadingPitch", double.NaN);
        store.Seed("SymbolMode", "Verbatim");
        store.Seed("NumberMode", "NoExiste");
        store.Seed("ProgrammingLanguage", "NoExiste");
        var coordinator = new ReaderSettingsCoordinator(store);

        var settings = coordinator.Load(
            new[] { "Interpret", "Literal" },
            new[] { "Interpret", "Omit" },
            new[] { "Contextual", "Digits" },
            new[] { "Natural", "Técnico" },
            new[] { "Español", "English" },
            new[] { "Automático", "Python", "C#" });

        Assert.Equal(5.0, settings.ReadingRate);
        Assert.Equal(0.0, settings.ReadingVolume);
        Assert.Equal(1.0, settings.ReadingPitch);
        Assert.Equal("Interpret", settings.SymbolMode);
        Assert.Equal("Contextual", settings.NumberMode);
        Assert.Equal("Natural", settings.CodeReadingMode);
        Assert.Equal("Español", settings.ReadingCulture);
        Assert.Equal("Automático", settings.ProgrammingLanguage);
        Assert.True(settings.SymbolsEnabled);
        Assert.True(settings.OfflineOnly);
    }

    [Fact]
    public async Task Save_ReportsFailureWithoutThrowing()
    {
        var store = new FakePreferences { SetError = new IOException("disco lleno") };
        var coordinator = new ReaderSettingsCoordinator(store);
        string? message = null;
        coordinator.SaveFailed += m => message = m;

        await coordinator.SaveAsync("ReadingRate", 2.0);

        Assert.Contains("No se pudo guardar la preferencia", message);
        Assert.Contains("No se pudo acceder al archivo.", message);
    }

    [Fact]
    public void ClampHelpers_ShareRangesAndRejectNonFinite()
    {
        Assert.Equal(0.1, ReaderSettingsCoordinator.ClampReadingRate(-1));
        Assert.Equal(5.0, ReaderSettingsCoordinator.ClampReadingRate(99));
        Assert.Equal(1.0, ReaderSettingsCoordinator.ClampReadingRate(double.NaN));
        Assert.Equal(0.0, ReaderSettingsCoordinator.ClampReadingVolume(-1));
        Assert.Equal(1.0, ReaderSettingsCoordinator.ClampReadingVolume(double.PositiveInfinity));
        Assert.Equal(2.0, ReaderSettingsCoordinator.ClampReadingPitch(5));
        Assert.Equal(1.0, ReaderSettingsCoordinator.ClampReadingPitch(double.NaN));
        Assert.Equal(1.3, ReaderSettingsCoordinator.ClampReaderZoom(1.26));
        Assert.Equal(2.0, ReaderSettingsCoordinator.ClampReaderZoom(9));
        Assert.Equal(1.0, ReaderSettingsCoordinator.ClampReaderZoom(double.NaN));
    }

    [Fact]
    public async Task Save_QueuedWrites_SupersededIntermediateIsSkippedLatestWins()
    {
        var store = new FakePreferences();
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SetGates.Enqueue(firstGate);
        store.SetGates.Enqueue(thirdGate);
        var coordinator = new ReaderSettingsCoordinator(store);

        // Tres guardados rápidos de la misma clave (arrastre de un Slider): el
        // primero está escribiendo; el segundo y el tercero esperan su turno.
        var first = coordinator.SaveAsync("ReadingRate", 1.5);
        var second = coordinator.SaveAsync("ReadingRate", 2.0);
        var third = coordinator.SaveAsync("ReadingRate", 2.5);

        firstGate.SetResult();
        await first;
        // Al liberar el segundo también puede completarse: su puerta ya no existe
        // porque el coordinador debe omitir la escritura intermedia obsoleta.
        await second;
        thirdGate.SetResult();
        await third;

        Assert.Equal(new object?[] { 1.5, 2.5 },
            store.Writes.Where(w => w.Key == "ReadingRate").Select(w => w.Value).ToArray());
        Assert.Equal(2.5, store.Get<double?>("ReadingRate"));
    }

    [Fact]
    public async Task Save_WithCancelledToken_PropagatesWithoutWriting()
    {
        var store = new FakePreferences();
        var coordinator = new ReaderSettingsCoordinator(store);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.SaveAsync("ReadingRate", 2.0, cts.Token));

        Assert.Empty(store.Writes);
    }
}

public class DocumentImportCoordinatorTests
{
    [Fact]
    public async Task Paste_OversizedText_IsTruncated()
    {
        var coordinator = new DocumentImportCoordinator(new FakeDocuments(),
            () => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>(new string('a', DocumentImportCoordinator.MaxPastedLength + 1)));

        var result = await coordinator.PasteAsync();

        Assert.Equal(DocumentImportCoordinator.MaxPastedLength, result.Text!.Length);
        Assert.Contains("recortado", result.Status);
    }

    [Fact]
    public async Task Paste_BlankText_KeepsCurrentContent()
    {
        var coordinator = new DocumentImportCoordinator(new FakeDocuments(),
            () => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>("   "));

        var result = await coordinator.PasteAsync();

        Assert.Same(PasteOutcome.Unchanged, result);
    }

    [Fact]
    public async Task Import_Cancelled_DoesNotCallImporter()
    {
        var documents = new FakeDocuments();
        var coordinator = new DocumentImportCoordinator(documents,
            () => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>(null));

        var result = await coordinator.ImportAsync();

        Assert.Null(result.Document);
        Assert.Null(result.Error);
        Assert.Empty(documents.Paths);
    }

    [Fact]
    public async Task Import_Error_IsTranslatedToUserMessage()
    {
        var documents = new FakeDocuments
        {
            ImportError = new InvalidDataException("Formato no soportado")
        };
        var coordinator = new DocumentImportCoordinator(documents,
            () => Task.FromResult<string?>("roto.txt"),
            () => Task.FromResult<string?>(null));

        var result = await coordinator.ImportAsync();

        Assert.Equal("No se pudo importar: Formato no soportado", result.Error);
    }

    [Fact]
    public async Task Paste_StaleResult_IsDiscardedWhenNewerPasteStarts()
    {
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var coordinator = new DocumentImportCoordinator(new FakeDocuments(),
            () => Task.FromResult<string?>(null),
            () => Interlocked.Increment(ref calls) == 1 ? first.Task : secondGate.Task);

        var stalePaste = coordinator.PasteAsync();
        var freshPaste = coordinator.PasteAsync();
        first.SetResult("texto viejo");
        secondGate.SetResult("texto nuevo");

        var staleResult = await stalePaste;
        var freshResult = await freshPaste;

        // El pegado lento no pisa al más reciente: se descarta como «sin cambios».
        Assert.Same(PasteOutcome.Unchanged, staleResult);
        Assert.Equal("texto nuevo", freshResult.Text);
    }

    [Fact]
    public async Task Paste_CancelledWhileWaiting_PropagatesCancellation()
    {
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var coordinator = new DocumentImportCoordinator(new FakeDocuments(),
            () => Task.FromResult<string?>(null), () => gate.Task);

        var paste = coordinator.PasteAsync(cts.Token);
        cts.Cancel();
        gate.SetResult("tarde");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => paste.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Import_CancelledWhilePicking_PropagatesInsteadOfUserError()
    {
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var coordinator = new DocumentImportCoordinator(new FakeDocuments(),
            () => gate.Task, () => Task.FromResult<string?>(null));

        var import = coordinator.ImportAsync(cts.Token);
        cts.Cancel();
        gate.SetResult("doc.txt");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => import.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}

public class PlaybackPresentationCoordinatorTests
{
    [Fact]
    public async Task Toggle_PausesResumesOrStarts()
    {
        var playback = new FakePlayback();
        var coordinator = new PlaybackPresentationCoordinator(playback);
        var starts = 0;

        await coordinator.ToggleAsync(() => { starts++; return Task.CompletedTask; });
        Assert.Equal(1, starts);

        playback.State = PlaybackState.Playing;
        await coordinator.ToggleAsync(() => { starts++; return Task.CompletedTask; });
        Assert.Equal(1, playback.PauseCalls);

        await coordinator.ToggleAsync(() => { starts++; return Task.CompletedTask; });
        Assert.Equal(1, playback.ResumeCalls);
        Assert.Equal(1, starts);
    }

    [Fact]
    public void Presentation_FollowsRealState()
    {
        var playback = new FakePlayback();
        var coordinator = new PlaybackPresentationCoordinator(playback);

        Assert.Equal("▶", coordinator.Glyph);
        Assert.Equal("Leer en voz alta", coordinator.Label);
        Assert.Equal("▶  Reproducir", coordinator.Text);
        Assert.Equal("play.svg", coordinator.Icon);
        Assert.True(coordinator.CanToggle(hasText: true));
        Assert.False(coordinator.CanToggle(hasText: false));

        playback.State = PlaybackState.Playing;
        Assert.True(coordinator.HoldsVoice);
        Assert.Equal("❚❚", coordinator.Glyph);
        Assert.Equal("Pausar lectura", coordinator.Label);
        Assert.Equal("❚❚  Pausar", coordinator.Text);
        Assert.Equal("pause.svg", coordinator.Icon);

        playback.State = PlaybackState.Paused;
        Assert.Equal("▶  Reanudar", coordinator.Text);
        Assert.True(coordinator.CanToggle(hasText: false));

        playback.State = PlaybackState.Stopping;
        Assert.False(coordinator.CanToggle(hasText: true));
    }

    [Fact]
    public void Presentation_InitializingCountsAsPlaying()
    {
        var playback = new FakePlayback { State = PlaybackState.Initializing };
        var coordinator = new PlaybackPresentationCoordinator(playback);

        Assert.True(PlaybackPresentationCoordinator.IsPlayingState(PlaybackState.Initializing));
        Assert.True(coordinator.IsPlaying);
        Assert.True(coordinator.HoldsVoice);
        Assert.False(coordinator.IsPaused);
        Assert.Equal("❚❚", coordinator.Glyph);
        Assert.Equal("Pausar lectura", coordinator.Label);
    }

    [Fact]
    public async Task PauseAndResume_DelegateToEngineWithToken()
    {
        var playback = new FakePlayback();
        var coordinator = new PlaybackPresentationCoordinator(playback);
        using var cts = new CancellationTokenSource();

        await coordinator.PauseAsync(cts.Token);
        await coordinator.ResumeAsync(cts.Token);
        await coordinator.StopAsync(cts.Token);

        Assert.Equal(1, playback.PauseCalls);
        Assert.Equal(1, playback.ResumeCalls);
        Assert.Equal(1, playback.StopCalls);
    }
}

public class VoicePresentationCoordinatorTests
{
    [Fact]
    public async Task Load_MissingPersistedVoice_ClearsDefaultAndPersistsAlternative()
    {
        var catalog = new FakeCatalog
        {
            Voices = new[] { VoiceFactory.Create("v1", "Ana") },
            DefaultVoiceId = "desinstalada"
        };
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());
        var statuses = new List<string>();

        var result = await coordinator.LoadAsync(false, true, statuses.Add);

        Assert.Equal(VoiceLoadOutcome.Loaded, result.Outcome);
        Assert.Equal("v1", result.Chosen!.VoiceId);
        Assert.True(result.PersistChosen);
        Assert.Equal(1, catalog.ClearDefaultCalls);
        Assert.Contains("ya no está instalada", statuses[^1]);

        await coordinator.ApplyRestoredAsync(result.Chosen, true, result.PersistChosen);
        var selection = Assert.Single(catalog.Selections);
        Assert.True(selection.Persist);
    }

    [Fact]
    public async Task Load_OnlyOnceUnlessForced()
    {
        var catalog = new FakeCatalog { Voices = new[] { VoiceFactory.Create("v1") } };
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());

        await coordinator.LoadAsync(false, true, _ => { });
        await coordinator.LoadAsync(false, true, _ => { });
        Assert.Equal(1, catalog.GetVoicesCalls);

        await coordinator.LoadAsync(true, true, _ => { });
        Assert.Equal(2, catalog.GetVoicesCalls);
        Assert.Equal(1, catalog.InvalidateCalls);
    }

    [Fact]
    public async Task Load_WhilePlaying_IsBlockedWithoutQuerying()
    {
        var catalog = new FakeCatalog { Voices = new[] { VoiceFactory.Create("v1") } };
        var playback = new FakePlayback { State = PlaybackState.Playing };
        var coordinator = new VoicePresentationCoordinator(catalog, playback);
        var statuses = new List<string>();

        var result = await coordinator.LoadAsync(false, true, statuses.Add);

        Assert.Equal(VoiceLoadOutcome.Blocked, result.Outcome);
        Assert.Equal(0, catalog.GetVoicesCalls);
        Assert.Equal("Detén la lectura para actualizar las voces.", statuses[^1]);
    }

    [Fact]
    public async Task Select_Superseded_DoesNotTouchCatalog()
    {
        var catalog = new FakeCatalog();
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());

        var result = await coordinator.SelectAsync(VoiceFactory.Option("v1"), true,
            isCurrentSelection: () => false, playbackActive: () => false,
            reportStatus: _ => { }, revertSelection: () => { });

        Assert.Equal(VoiceSelectionOutcome.Superseded, result.Outcome);
        Assert.Empty(catalog.Selections);
    }

    [Fact]
    public async Task Select_WhilePlaying_IsRejectedAndReverted()
    {
        var catalog = new FakeCatalog();
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());
        string? status = null;
        var reverted = false;

        var result = await coordinator.SelectAsync(VoiceFactory.Option("v1"), true,
            isCurrentSelection: () => true, playbackActive: () => true,
            reportStatus: m => status = m, revertSelection: () => reverted = true);

        Assert.Equal(VoiceSelectionOutcome.RejectedWhilePlaying, result.Outcome);
        Assert.Equal("Detén la lectura para cambiar la voz.", status);
        Assert.True(reverted);
        Assert.Empty(catalog.Selections);
    }

    [Fact]
    public async Task Load_WhileInitializing_IsBlockedWithoutQuerying()
    {
        var catalog = new FakeCatalog { Voices = new[] { VoiceFactory.Create("v1") } };
        var playback = new FakePlayback { State = PlaybackState.Initializing };
        var coordinator = new VoicePresentationCoordinator(catalog, playback);
        var statuses = new List<string>();

        var result = await coordinator.LoadAsync(false, true, statuses.Add);

        Assert.Equal(VoiceLoadOutcome.Blocked, result.Outcome);
        Assert.Equal(0, catalog.GetVoicesCalls);
        Assert.Equal("Detén la lectura para actualizar las voces.", statuses[^1]);
    }

    [Fact]
    public async Task Load_ConcurrentForcedCalls_ShareOneCatalogQuery()
    {
        var catalog = new FakeCatalog { Voices = new[] { VoiceFactory.Create("v1") } };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.GetVoicesGate = gate;
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());

        var first = coordinator.LoadAsync(true, true, _ => { });
        var second = coordinator.LoadAsync(true, true, _ => { });
        gate.SetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        // Aunque ambas pidan refresco forzado, la segunda no repite la síntesis
        // de verificación de una consulta que ya terminó mientras esperaba.
        Assert.Equal(1, catalog.GetVoicesCalls);
        Assert.Equal(VoiceLoadOutcome.Loaded, results[0].Outcome);
        Assert.Equal(VoiceLoadOutcome.Skipped, results[1].Outcome);
    }

    [Fact]
    public async Task Load_ConcurrentForcedCallsWithDifferentFilter_DoNotShareResult()
    {
        var catalog = new FakeCatalog
        {
            Voices = new[]
            {
                VoiceFactory.Create("local", "Local", offline: true),
                VoiceFactory.Create("nube", "Nube", offline: false,
                    state: Lector.Shared.Enums.VoiceAvailabilityState.RequiresInternet)
            }
        };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.GetVoicesGate = gate;
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());

        var offlineOnlyLoad = coordinator.LoadAsync(true, true, _ => { });
        var allVoicesLoad = coordinator.LoadAsync(true, false, _ => { });
        gate.SetResult();
        var results = await Task.WhenAll(offlineOnlyLoad, allVoicesLoad)
            .WaitAsync(TimeSpan.FromSeconds(5));

        // Compartir entre filtros distintos dejaría la lista equivocada: la
        // segunda llamada repite la consulta con su propio filtro.
        Assert.Equal(2, catalog.GetVoicesCalls);
        Assert.Single(results[0].Options);
        Assert.Equal(2, results[1].Options.Count);
    }

    [Fact]
    public async Task Load_FilterChangedWhileLoadInFlight_DoesNotSkipWithStaleFilter()
    {
        var catalog = new FakeCatalog
        {
            Voices = new[]
            {
                VoiceFactory.Create("local", "Local", offline: true),
                VoiceFactory.Create("nube", "Nube", offline: false,
                    state: Lector.Shared.Enums.VoiceAvailabilityState.RequiresInternet)
            }
        };
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());
        await coordinator.LoadAsync(false, false, _ => { });

        // Carga en vuelo con el filtro anterior.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.GetVoicesGate = gate;
        var inFlight = coordinator.LoadAsync(true, false, _ => { });

        // El usuario activa «solo locales» mientras la carga sigue: se invalida el
        // catálogo y se pide otra carga con el filtro nuevo.
        coordinator.MarkVoicesDirty();
        var filtered = coordinator.LoadAsync(false, true, _ => { });
        gate.SetResult();
        var results = await Task.WhenAll(inFlight, filtered).WaitAsync(TimeSpan.FromSeconds(5));

        // La segunda carga no puede salir como «Skipped» con el resultado del
        // filtro anterior: la lista mostraría voces de red con «Modo Offline».
        Assert.Equal(VoiceLoadOutcome.Loaded, results[1].Outcome);
        Assert.Single(results[1].Options);
        Assert.Equal("local", results[1].Options[0].VoiceId);
        Assert.Equal(3, catalog.GetVoicesCalls);
    }

    [Fact]
    public async Task Select_SupersededWhileApplying_DoesNotReportStaleAppliedStatus()
    {
        var catalog = new FakeCatalog();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.SelectGate = gate;
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());
        var statuses = new List<string>();
        var current = "a";

        var first = VoiceFactory.Option("a", "Ana");
        var second = VoiceFactory.Option("b", "Beto");
        var firstCall = coordinator.SelectAsync(first, true,
            isCurrentSelection: () => current == "a", playbackActive: () => false,
            reportStatus: statuses.Add, revertSelection: () => { });
        current = "b";
        var secondCall = coordinator.SelectAsync(second, true,
            isCurrentSelection: () => current == "b", playbackActive: () => false,
            reportStatus: statuses.Add, revertSelection: () => { });
        gate.SetResult();
        var results = await Task.WhenAll(firstCall, secondCall).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(VoiceSelectionOutcome.Superseded, results[0].Outcome);
        Assert.Equal(VoiceSelectionOutcome.Applied, results[1].Outcome);
        Assert.DoesNotContain($"Voz aplicada: {first.Label}", statuses);
        Assert.Contains($"Voz aplicada: {second.Label}", statuses);
        Assert.Equal("b", catalog.Selections[^1].Voice.Voice.Id);
    }

    [Fact]
    public async Task Load_WithCancelledToken_PropagatesWithoutQuerying()
    {
        var catalog = new FakeCatalog { Voices = new[] { VoiceFactory.Create("v1") } };
        var coordinator = new VoicePresentationCoordinator(catalog, new FakePlayback());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.LoadAsync(false, true, _ => { }, cts.Token));

        Assert.Equal(0, catalog.GetVoicesCalls);
    }
}

public class ProfilePresentationCoordinatorTests
{
    private static VoiceProfile Profile(string id = "p1", string voiceId = "v1") =>
        new(id, "Perfil", voiceId, "fake-engine", 1.2, 0.7, 1.1);

    [Fact]
    public void Save_WithoutVoice_DoesNotPersist()
    {
        var store = new FakeProfiles();
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));

        var result = coordinator.Save(null, "Nombre", null, 1.0, 1.0, 1.0);

        Assert.Null(result.Profile);
        Assert.Empty(store.Stored);
        Assert.Equal("Selecciona una voz antes de guardar el perfil.", result.Status);
    }

    [Fact]
    public void Save_UsesSelectedProfileIdAndTrimsName()
    {
        var store = new FakeProfiles();
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));
        var existing = Profile();
        var voice = VoiceFactory.Option("v1", "Ana");

        var result = coordinator.Save(existing, "  Nombre limpio  ", voice, 1.5, 0.6, 1.2);

        Assert.NotNull(result.Profile);
        Assert.Equal(existing.Id, result.Profile!.Id);
        Assert.Equal("Nombre limpio", result.Profile.Name);
        Assert.Single(store.Stored);
    }

    [Fact]
    public async Task Apply_WhilePlaying_IsRejectedWithoutCallingStore()
    {
        var store = new FakeProfiles();
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));

        var result = await coordinator.ApplyAsync(Profile(), () => true, Array.Empty<VoiceOption>());

        Assert.Equal(ProfileApplyOutcome.RejectedWhilePlaying, result.Outcome);
        Assert.Equal(0, store.ApplyCalls);
        Assert.Contains("Detén la lectura para aplicar un perfil", result.Status);
    }

    [Fact]
    public async Task Apply_MatchesVoiceAndUpdatesUiInsideGate()
    {
        var store = new FakeProfiles();
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));
        var profile = Profile();
        var voice = VoiceFactory.Option("v1", "Ana");
        VoiceOption? applied = null;

        var result = await coordinator.ApplyAsync(profile, () => false, new[] { voice },
            (match, _) => applied = match);

        Assert.Equal(ProfileApplyOutcome.Applied, result.Outcome);
        Assert.Equal(1, store.ApplyCalls);
        Assert.Same(voice, applied);
        Assert.Equal($"Perfil aplicado: {profile.Name}", result.Status);
    }

    [Fact]
    public async Task Apply_StoreBusy_IsRejectedLikePlaying()
    {
        var store = new FakeProfiles
        {
            ApplyError = new Lector.Shared.Errors.SpeechEngineBusyException("ocupado")
        };
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));

        var result = await coordinator.ApplyAsync(Profile(), () => false, Array.Empty<VoiceOption>());

        Assert.Equal(ProfileApplyOutcome.RejectedWhilePlaying, result.Outcome);
        Assert.Contains("Detén la lectura para aplicar un perfil", result.Status);
        Assert.Equal(1, store.ApplyCalls);
    }

    [Fact]
    public async Task Apply_WithCancelledToken_PropagatesWithoutCallingStore()
    {
        var store = new FakeProfiles();
        var coordinator = new ProfilePresentationCoordinator(store, new SemaphoreSlim(1, 1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.ApplyAsync(Profile(), () => false, Array.Empty<VoiceOption>(),
                ct: cts.Token));

        Assert.Equal(0, store.ApplyCalls);
    }
}
