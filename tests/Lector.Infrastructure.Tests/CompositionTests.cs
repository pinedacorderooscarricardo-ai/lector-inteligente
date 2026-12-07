using Lector.Core.Abstractions;
using Lector.Infrastructure.Composition;
using Lector.Infrastructure.Storage;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// La composición compartida debe construir el mismo grafo para la CLI y la app, y
/// fallar de forma visible cuando no hay ningún motor de voz registrado.
/// </summary>
public class CompositionTests
{
    [Fact]
    public void CreateReadingCoordinator_ReturnsWiredCoordinator()
    {
        var coordinator = LectorComposition.CreateReadingCoordinator(new StubPlayback());

        Assert.NotNull(coordinator);
    }

    [Fact]
    public void CreateVoiceCatalog_WithoutEngine_ReportsAndThrows()
    {
        using var store = new LocalStore(TempFile());

        var error = Assert.Throws<NotSupportedException>(
            () => LectorComposition.CreateVoiceCatalog(store));
        Assert.Contains("motores", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateVoiceCatalog_WithEngine_ExposesItsVoices()
    {
        using var store = new LocalStore(TempFile());
        var catalog = LectorComposition.CreateVoiceCatalog(store, new FakeEngine("local"));

        var voice = Assert.Single(await catalog.GetVoicesAsync());

        Assert.Equal("local", voice.EngineId);
        Assert.Equal("v-local", voice.Voice.Id);
    }

    [Fact]
    public void Create_ReturnsAllSharedServices()
    {
        var path = TempFile();
        var services = LectorComposition.Create(path, new FakeEngine("local"), new StubPlayback());
        try
        {
            Assert.NotNull(services.Store);
            Assert.NotNull(services.VoiceCatalog);
            Assert.NotNull(services.Reading);
            Assert.NotNull(services.Documents);
            Assert.True(File.Exists(path));
        }
        finally
        {
            services.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void Create_WhenNoEngineCanRegister_ReleasesDatabase()
    {
        var path = TempFile();

        Assert.Throws<NotSupportedException>(
            () => LectorComposition.Create(path, new FakeEngine(string.Empty), new StubPlayback()));

        // Si la composición no cerrara el almacén, el pool de SQLite mantendría el
        // archivo abierto y el borrado fallaría en Windows.
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");

    private sealed class FakeEngine : ISpeechEngine
    {
        public FakeEngine(string id) => Id = id;

        public string Id { get; }
        public string DisplayName => Id;
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(new[]
            {
                new SpeechVoice("v-local", "Local", "es-ES", "Local", IsOffline: false,
                    EngineId: Id)
            });

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;

        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }

#pragma warning disable CS0067 // eventos exigidos por el contrato y no usados aquí
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
#pragma warning restore CS0067

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubPlayback : ISpeechPlaybackEngine
    {
        public PlaybackState State => PlaybackState.Idle;

        public PlaybackStatus CurrentStatus => new(PlaybackState.Idle, 0, 0, 0, null);

        public event EventHandler<PlaybackStatus>? StatusChanged { add { } remove { } }
        public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

        public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
