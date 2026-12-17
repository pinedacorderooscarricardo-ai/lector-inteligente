using Lector.Presentation.ViewModels;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.App.Tests;

// Fakes manuales: la suite existente no usa frameworks de mocking y aquí tampoco
// hace falta. Cada fake registra lo que el ViewModel le pide y permite inyectar
// fallos sin infraestructura real (SQLite, motores de voz o hilos de UI).

internal sealed class FakePreferences : IPreferencesStore
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    public List<(string Key, object? Value)> Writes { get; } = new();
    public Exception? GetError { get; set; }
    public Exception? SetError { get; set; }
    public TaskCompletionSource? SetGate { get; set; }

    /// <summary>Puertas por escritura en orden de llamada: permite retener la
    /// primera escritura y liberar las demás en el orden que la prueba elija.</summary>
    public Queue<TaskCompletionSource> SetGates { get; } = new();

    /// <summary>Última escritura solicitada: permite esperar su finalización real.</summary>
    public Task? LastWrite { get; private set; }

    public void Seed<T>(string key, T value) => _values[key] = value;

    public T? Get<T>(string key)
    {
        if (GetError is not null) throw GetError;
        return _values.TryGetValue(key, out var value) && value is T typed ? typed : default;
    }

    public Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        // La escritura se registra al solicitarse: PersistAsync es fire-and-forget
        // en el ViewModel y la prueba no debe esperar a una tarea desechada.
        Writes.Add((key, value));
        _values[key] = value;
        var gate = SetGate ?? (SetGates.Count > 0 ? SetGates.Dequeue() : null);
        LastWrite = CompleteWriteAsync(gate, ct);
        return LastWrite;
    }

    private async Task CompleteWriteAsync(TaskCompletionSource? gate, CancellationToken ct)
    {
        if (gate is not null) await gate.Task.WaitAsync(ct);
        if (SetError is not null) throw SetError;
    }

    public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
}

internal sealed class FakePlayback : ISpeechPlaybackEngine
{
    public PlaybackState State { get; set; } = PlaybackState.Idle;
    public PlaybackStatus CurrentStatus { get; private set; } =
        new(PlaybackState.Idle, 0, 0, 0, null);

    public List<PlaybackRequest> PlayRequests { get; } = new();
    public List<int> SkipDeltas { get; } = new();
    public List<int> ParagraphSkipDeltas { get; } = new();
    public int PauseCalls { get; private set; }
    public int ResumeCalls { get; private set; }
    public int StopCalls { get; private set; }

    public Exception? PlayError { get; set; }
    public TaskCompletionSource? PlayGate { get; set; }
    public TaskCompletionSource? SkipGate { get; set; }

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        PlayRequests.Add(request);
        State = PlaybackState.Playing;
        if (PlayGate is not null) await PlayGate.Task.WaitAsync(ct);
        if (PlayError is not null) throw PlayError;
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        PauseCalls++;
        State = PlaybackState.Paused;
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ResumeCalls++;
        State = PlaybackState.Playing;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCalls++;
        State = PlaybackState.Stopped;
        return Task.CompletedTask;
    }

    public async Task SkipAsync(int fragmentDelta, CancellationToken ct = default)
    {
        SkipDeltas.Add(fragmentDelta);
        if (SkipGate is not null)
            await SkipGate.Task.WaitAsync(ct);
    }

    public async Task SkipParagraphAsync(int paragraphDelta, CancellationToken ct = default)
    {
        ParagraphSkipDeltas.Add(paragraphDelta);
        if (SkipGate is not null)
            await SkipGate.Task.WaitAsync(ct);
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public void RaiseStatus(PlaybackStatus status)
    {
        // Un estado de una sesión anterior no cambia el estado vigente del motor
        // simulado; el evento sí se entrega para probar el filtro de la interfaz.
        if (status.SessionGeneration >= CurrentStatus.SessionGeneration)
        {
            CurrentStatus = status;
            State = status.State;
        }
        StatusChanged?.Invoke(this, status);
    }

    public void RaiseError(SpeechError error) => ErrorOccurred?.Invoke(this, error);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeCatalog : IVoiceCatalog
{
    public string? DefaultVoiceId { get; set; }
    public string? DefaultEngineId { get; set; }
    public IReadOnlyList<VoiceAvailability> Voices { get; set; } = Array.Empty<VoiceAvailability>();
    public Exception? GetVoicesError { get; set; }
    public Exception? SelectError { get; set; }
    public TaskCompletionSource? GetVoicesGate { get; set; }
    public TaskCompletionSource? SelectGate { get; set; }

    public int GetVoicesCalls { get; private set; }
    public int InvalidateCalls { get; private set; }
    public int ClearDefaultCalls { get; private set; }

    public List<(VoiceAvailability Voice, bool RequireVerified, bool Persist)> Selections { get; } = new();

    public int RegisterEngines(IEnumerable<ISpeechEngine> engines) => 0;

    public void EnsureHasEngines() { }

    public async Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default)
    {
        GetVoicesCalls++;
        if (GetVoicesGate is not null) await GetVoicesGate.Task.WaitAsync(ct);
        if (GetVoicesError is not null) throw GetVoicesError;
        return Voices;
    }

    public async Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default)
    {
        Selections.Add((voice, requireVerified, persist));
        if (SelectGate is not null) await SelectGate.Task.WaitAsync(ct);
        if (SelectError is not null) throw SelectError;
    }

    public void InvalidateVerification() => InvalidateCalls++;

    public void ClearDefaultVoice()
    {
        ClearDefaultCalls++;
        DefaultVoiceId = null;
    }

    public event EventHandler<SpeechError>? ErrorOccurred;

    public void RaiseError(SpeechError error) => ErrorOccurred?.Invoke(this, error);
}

internal sealed class FakeDocuments : IDocumentImportService
{
    public Func<string, ImportedDocument>? Importer { get; set; }
    public Exception? ImportError { get; set; }
    public List<string> Paths { get; } = new();

    public bool IsSupported(string path) => true;

    public Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default)
    {
        Paths.Add(path);
        if (ImportError is not null)
            return Task.FromException<ImportedDocument>(ImportError);
        if (Importer is null)
            return Task.FromException<ImportedDocument>(new InvalidOperationException("Sin importador configurado."));
        return Task.FromResult(Importer(path));
    }
}

internal sealed class FakeProfiles : IVoiceProfileStore
{
    public List<VoiceProfile> Stored { get; } = new();
    public VoiceProfile? Active { get; set; }
    public Exception? GetProfilesError { get; set; }
    public Exception? ApplyError { get; set; }
    public Exception? SaveError { get; set; }
    public Exception? DuplicateError { get; set; }
    public Exception? DeleteError { get; set; }
    public int ApplyCalls { get; private set; }
    public VoiceProfile? Applied { get; private set; }

    public IReadOnlyList<VoiceProfile> GetProfiles()
    {
        if (GetProfilesError is not null) throw GetProfilesError;
        return Stored.ToArray();
    }

    public VoiceProfile? GetActiveProfile() => Active;

    public void SaveProfile(VoiceProfile profile)
    {
        if (SaveError is not null) throw SaveError;
        Stored.RemoveAll(p => p.Id == profile.Id);
        Stored.Add(profile);
    }

    public bool DeleteProfile(string profileId)
    {
        if (DeleteError is not null) throw DeleteError;
        var index = Stored.FindIndex(p => p.Id == profileId);
        if (index < 0) return false;
        Stored.RemoveAt(index);
        if (Active?.Id == profileId) Active = null;
        return true;
    }

    public VoiceProfile? DuplicateProfile(string profileId, string? newName = null)
    {
        if (DuplicateError is not null) throw DuplicateError;
        var origin = Stored.FirstOrDefault(p => p.Id == profileId);
        if (origin is null) return null;
        var copy = origin with
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = newName ?? $"{origin.Name} (copia)"
        };
        Stored.Add(copy);
        return copy;
    }

    public Task ApplyProfileAsync(VoiceProfile profile, CancellationToken ct = default)
    {
        ApplyCalls++;
        Applied = profile;
        if (ApplyError is not null) return Task.FromException(ApplyError);
        Active = profile;
        return Task.CompletedTask;
    }
}

internal sealed class FakeHistory : IReadingHistoryStore
{
    public List<ReadingHistoryEntry> Entries { get; } = new();
    public int AddCalls { get; private set; }

    public IReadOnlyList<ReadingHistoryEntry> GetRecent(int limit = 50) =>
        Entries.OrderByDescending(e => e.AddedAtUtcTicks).Take(limit).ToArray();

    public void Add(ReadingHistoryEntry entry)
    {
        AddCalls++;
        Entries.RemoveAll(e => e.SourcePath == entry.SourcePath);
        Entries.Add(entry);
    }

    public bool Delete(string entryId)
    {
        var index = Entries.FindIndex(e => e.Id == entryId);
        if (index < 0) return false;
        Entries.RemoveAt(index);
        return true;
    }

    public void Clear() => Entries.Clear();
}

internal sealed class FakeTextProcessor : ITextProcessor
{
    public List<TextProcessingOptions?> SeenOptions { get; } = new();
    public List<string> SeenTexts { get; } = new();
    public Func<string, string> Transform { get; set; } = text => text;

    public ProcessedText Process(string text, TextProcessingOptions? options = null)
    {
        SeenTexts.Add(text);
        SeenOptions.Add(options);
        return new ProcessedText(Transform(text), Array.Empty<ProcessingNote>());
    }
}

internal sealed class FakeCodeEngine : ICodeReadingEngine
{
    public List<CodeReadingOptions?> SeenOptions { get; } = new();
    public string Narration { get; set; } = "narración de código";

    public CodeReadingResult Read(string source, CodeReadingOptions? options = null)
    {
        SeenOptions.Add(options);
        return new CodeReadingResult(Narration, "csharp",
            Array.Empty<CodeStatement>(), Array.Empty<ProcessingNote>());
    }

    public string DetectLanguage(string source) => "csharp";

    public LanguageDetection DetectLanguageDetailed(string source, string? fileName = null) =>
        new("csharp", 0.9, null);

    public Task<CodeReadingResult> ReadAsync(string source, CodeReadingOptions? options = null,
        CancellationToken ct = default) => Task.FromResult(Read(source, options));
}

/// <summary>
/// Ensambla un MainViewModel con todos los fakes y los delegados de plataforma
/// sustituidos. La configuración se hace sobre el harness antes de llamar a Create().
/// </summary>
internal sealed class Harness
{
    public FakePreferences Preferences { get; } = new();
    public FakePlayback Playback { get; } = new();
    public FakeCatalog Catalog { get; } = new();
    public FakeDocuments Documents { get; } = new();
    public FakeProfiles Profiles { get; } = new();
    public FakeHistory History { get; } = new();
    public FakeTextProcessor TextProcessor { get; } = new();
    public FakeCodeEngine CodeEngine { get; } = new();

    public Func<Task<string?>> PasteText { get; set; } = () => Task.FromResult<string?>(null);
    public Func<Task<string?>> PickFile { get; set; } = () => Task.FromResult<string?>(null);

    public ReadingCoordinator CreateCoordinator() =>
        new(TextProcessor, CodeEngine, Playback);

    public MainViewModel Create() => new(CreateCoordinator(), Playback, Catalog, Preferences,
        Documents, Profiles,
        pasteText: () => PasteText(),
        pickFile: () => PickFile(),
        // Sin bucle de UI en las pruebas: todo se ejecuta en el hilo actual.
        dispatch: action => action(),
        isMainThread: () => true,
        history: History);
}

internal static class VoiceFactory
{
    public static VoiceAvailability Create(string id, string name = "Voz", string culture = "es-ES",
        bool offline = true, VoiceAvailabilityState state = VoiceAvailabilityState.VerifiedOffline,
        string engineId = "fake-engine", string platform = "Windows") =>
        new(new SpeechVoice(id, name, culture, name, offline), engineId, offline, platform, state);

    public static VoiceOption Option(string id, string name = "Voz", bool offline = true)
    {
        var availability = Create(id, name, offline: offline);
        return new VoiceOption(VoicePresentation.KeyOf(availability),
            VoicePresentation.LabelOf(availability), availability);
    }
}
