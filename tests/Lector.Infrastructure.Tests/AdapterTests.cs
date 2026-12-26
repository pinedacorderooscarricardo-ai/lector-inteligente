using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;
using Lector.TestSupport;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class AdapterTests
{
    [Fact]
    public async Task VoiceManager_SelectWithoutPersist_LeavesDefaultsUnchanged()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        var engine = new FakeVoiceEngine("local");
        manager.RegisterEngine(engine);
        var voice = Assert.Single(await manager.GetVoicesAsync());

        await manager.SelectAvailableAsync(voice, requireVerified: true, persist: false);

        Assert.Equal("v-local", engine.CurrentVoiceId);
        Assert.Null(manager.DefaultVoiceId);
        Assert.Null(store.GetSetting<string>("DefaultVoiceId"));
        Assert.Null(store.GetSetting<string>("DefaultEngineId"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_RoundTripsAndFallsBackOnCorruptValue()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var adapter = new PreferencesStoreAdapter(store);

        await adapter.SetAsync("Velocidad", 1.5);
        Assert.Equal(1.5, adapter.Get<double>("Velocidad"));

        store.SetSetting("Roto", "{no-es-json");
        Assert.Equal(0, adapter.Get<int>("Roto"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_PersistsNullWithoutThrowing()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var adapter = new PreferencesStoreAdapter(store);

        await adapter.SetAsync<string?>("SinValor", null);

        Assert.Null(adapter.Get<string>("SinValor"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_WriteFailureIsObservable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        var store = new LocalStore(path);
        var adapter = new PreferencesStoreAdapter(store);
        store.Dispose();
        File.Delete(path);
        Directory.CreateDirectory(path); // la ruta de la BD pasa a ser un directorio

        try
        {
            // El adaptador no traga el error: MainViewModel.PersistAsync debe poder
            // capturarlo y mostrar el mensaje al usuario.
            var error = await Assert.ThrowsAnyAsync<Exception>(() => adapter.SetAsync("Velocidad", 1.5));
            Assert.IsNotType<OperationCanceledException>(error);
        }
        finally
        {
            Directory.Delete(path);
        }
    }

    [Fact]
    public void VoiceCatalogAdapter_ForwardsEngineErrors()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var adapter = new VoiceCatalogAdapter(new VoiceManager(store));
        var errors = new List<string>();
        adapter.ErrorOccurred += (_, e) => errors.Add(e.Message);

        var error = Assert.Throws<NotSupportedException>(() => adapter.EnsureHasEngines());

        Assert.Contains("No hay motores", error.Message, StringComparison.Ordinal);
        Assert.Contains(errors, m => m.Contains("No hay motores", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VoiceCatalogAdapter_VerifiesRegistersAndHonoursPersistFlag()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        var adapter = new VoiceCatalogAdapter(manager);
        var engine = new FakeVoiceEngine("local");
        Assert.Equal(1, adapter.RegisterEngines(new[] { engine }));
        adapter.EnsureHasEngines();

        var voices = await adapter.GetVoicesAsync();
        var voice = Assert.Single(voices);
        Assert.True(voice.IsAvailableOffline);

        await adapter.SelectAvailableAsync(voice, true, persist: false);
        Assert.Equal("v-local", engine.CurrentVoiceId);
        Assert.Null(adapter.DefaultVoiceId);
    }

    [Fact]
    public async Task DocumentImportAdapter_ImportsTextAndRejectsUnknownFormat()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "Hola mundo");
        var adapter = new DocumentImportAdapter();
        try
        {
            var document = await adapter.ImportAsync(path);
            Assert.Equal("Hola mundo", document.Content);
            Assert.True(adapter.IsSupported(path));
        }
        finally
        {
            File.Delete(path);
        }

        // DocumentImporter comprueba File.Exists antes que el formato: hay que crear el archivo.
        var unknown = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.xyz");
        File.WriteAllText(unknown, "x");
        try
        {
            var error = await Assert.ThrowsAsync<NotSupportedException>(() => adapter.ImportAsync(unknown));
            Assert.Contains("Formato no compatible", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(unknown);
        }
    }

    [Fact]
    public async Task PreferencesStoreAdapter_AppliesWritesInCallOrder()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        await using var adapter = new PreferencesStoreAdapter(store);

        // Sin esperar cada escritura: la cola debe aplicarlas en orden de llamada.
        var writes = Enumerable.Range(0, 50).Select(i => adapter.SetAsync("Contador", i)).ToArray();
        await Task.WhenAll(writes);

        Assert.Equal(49, adapter.Get<int>("Contador"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_FlushWaitsForPendingWrites()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        await using var adapter = new PreferencesStoreAdapter(store);

        _ = adapter.SetAsync("Clave", "primero");
        _ = adapter.SetAsync("Clave", "segundo");
        await adapter.FlushAsync();

        Assert.Equal("segundo", adapter.Get<string>("Clave"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_CanceledBeforeWriteDoesNotPersist()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        await using var adapter = new PreferencesStoreAdapter(store);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => adapter.SetAsync("Clave", 1, cts.Token));
        await adapter.FlushAsync();

        Assert.Null(adapter.Get<int?>("Clave"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_DisposeDrainsPendingWrites()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        using (var store = new LocalStore(path))
        {
            var adapter = new PreferencesStoreAdapter(store);
            _ = adapter.SetAsync("Clave", 7);
            await adapter.DisposeAsync();
        }

        using var reopened = new LocalStore(path);
        Assert.Equal(7, reopened.GetSetting<int>("Clave"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_FlushThenReopen_PreservesPreferencesAndHistory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = new LocalStore(path))
            {
                var adapter = new PreferencesStoreAdapter(store);
                // Escrituras encoladas sin esperar + historial: el volcado acotado
                // debe dejarlas íntegras antes de que el proceso termine.
                _ = adapter.SetAsync("Preferencia", "guardada");
                _ = adapter.SetAsync("Velocidad", 1.25);
                store.AddReadingHistory(new ReadingHistoryEntry(
                    "h1", "documento.txt", @"C:\docs\documento.txt", "txt", false,
                    DateTimeOffset.UtcNow.Ticks));

                await adapter.FlushAsync();
                await adapter.DisposeAsync();
            }

            using var reopened = new LocalStore(path);
            Assert.Equal("guardada", reopened.GetSetting<string>("Preferencia"));
            Assert.Equal(1.25, reopened.GetSetting<double>("Velocidad"));
            var entry = Assert.Single(reopened.GetReadingHistory());
            Assert.Equal("documento.txt", entry.Title);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(path + suffix); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public void PreferencesStoreAdapter_FlushTimeoutCoversBusyTimeout()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        using var adapter = new PreferencesStoreAdapter(store);

        // El volcado de cierre debe poder esperar todo lo que SQLite espera un
        // bloqueo; con menos, la última preferencia se perdía.
        Assert.True(adapter.FlushTimeout > TimeSpan.FromMilliseconds(LocalStore.BusyTimeoutMilliseconds),
            $"FlushTimeout ({adapter.FlushTimeout}) debe cubrir busy_timeout " +
            $"({LocalStore.BusyTimeoutMilliseconds} ms).");
    }

    [Fact]
    public async Task PreferencesStoreAdapter_BoundsQueuedWrites()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        using var store = new LocalStore(path);
        await using var adapter = new PreferencesStoreAdapter(store, queueCapacity: 2);

        // Otra conexión retiene el bloqueo de escritura: el consumidor se queda
        // dentro de SQLite (hasta busy_timeout) con la primera escritura.
        using var blocker = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        blocker.Open();
        using (var begin = blocker.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            begin.ExecuteNonQuery();
        }

        Task[] writes;
        try
        {
            writes = Enumerable.Range(0, 5).Select(i => adapter.SetAsync("Clave", i)).ToArray();

            // La cola acotada solo admite 2: con una cola ilimitada todas las
            // escrituras estarían dentro y el productor nunca esperaría.
            await Wait.UntilAsync(() => adapter.QueuedWrites == 2,
                "La cola no llegó a su capacidad máxima.");
            Assert.False(writes[4].IsCompleted);
        }
        finally
        {
            using var rollback = blocker.CreateCommand();
            rollback.CommandText = "ROLLBACK;";
            rollback.ExecuteNonQuery();
        }

        await Task.WhenAll(writes);
        Assert.Equal(4, adapter.Get<int>("Clave"));
    }

    private sealed class FakeVoiceEngine : ISpeechEngine, ISpeechEngineStateKeeper
    {
        public FakeVoiceEngine(string id) => Id = id;
        public string Id { get; }
        public string DisplayName => Id;
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId { get; private set; }
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(new[]
            {
                new SpeechVoice("v-local", "Local", "es-ES", "Local", true, EngineId: Id)
            });
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            CurrentVoiceId = voiceId;
            return Task.CompletedTask;
        }
        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));
        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public SpeechEngineState CaptureState() => new(CurrentVoiceId, 1, 1, 1);
        public Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning disable CS0067
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
#pragma warning restore CS0067
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
