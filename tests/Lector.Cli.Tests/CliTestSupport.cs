using Lector.Cli.Commands;
using Lector.Cli.Presentation;
using Lector.Cli.Services;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Reading;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Cli.Tests;

/// <summary>Consola falsa: captura salida y entrega líneas preparadas.</summary>
internal sealed class FakeConsole : ICliConsole
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public Queue<string?> InputLines { get; } = new();

    public TextWriter Out => _output;
    public TextWriter Error => _error;

    public void Write(string text) => _output.Write(text);
    public void WriteLine(string? text = null) => _output.WriteLine(text);

    public string? ReadLine() => InputLines.Count == 0 ? null : InputLines.Dequeue();

    public string OutputText => _output.ToString();
    public string ErrorText => _error.ToString();
}

/// <summary>Reproductor falso: registra llamadas y permite simular estados.</summary>
internal sealed class FakePlayback : ISpeechPlaybackEngine
{
    private EventHandler<PlaybackStatus>? _statusChanged;

    public PlaybackState State { get; set; } = PlaybackState.Idle;
    public PlaybackStatus CurrentStatus { get; set; } = new(PlaybackState.Idle, 0, 0, 0, null);
    public List<PlaybackRequest> PlayRequests { get; } = new();
    public int PauseCalls { get; private set; }
    public int ResumeCalls { get; private set; }
    public int StopCalls { get; private set; }
    public Func<PlaybackRequest, CancellationToken, Task>? OnPlay { get; set; }

    public event EventHandler<PlaybackStatus>? StatusChanged
    {
        add => _statusChanged += value;
        remove => _statusChanged -= value;
    }

    public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

    public void Raise(PlaybackStatus status)
    {
        CurrentStatus = status;
        State = status.State;
        _statusChanged?.Invoke(this, status);
    }

    /// <summary>Simula una lectura completa: arranca y termina.</summary>
    public void CompleteOnPlay() => OnPlay = (request, _) =>
    {
        Raise(new PlaybackStatus(PlaybackState.Playing, 1, 1, 0, request.SpokenText));
        Raise(new PlaybackStatus(PlaybackState.Completed, 1, 1, 1, request.SpokenText));
        return Task.CompletedTask;
    };

    public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        PlayRequests.Add(request);
        return OnPlay?.Invoke(request, ct) ?? Task.CompletedTask;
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
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Catálogo de voces falso con las voces que declare la prueba.</summary>
internal sealed class FakeVoiceCatalog : IVoiceCatalog
{
    public List<VoiceAvailability> Voices { get; } = new();
    public VoiceAvailability? Selected { get; private set; }
    public int SelectCalls { get; private set; }

    public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

    public string? DefaultVoiceId => null;

    public int RegisterEngines(IEnumerable<ISpeechEngine> engines) => 0;

    public void EnsureHasEngines()
    {
    }

    public Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<VoiceAvailability>>(Voices);

    public Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default)
    {
        SelectCalls++;
        Selected = voice;
        return Task.CompletedTask;
    }

    public void InvalidateVerification()
    {
    }

    public void ClearDefaultVoice()
    {
    }
}

/// <summary>Importador de documentos falso: devuelve el documento configurado.</summary>
internal sealed class FakeDocumentImportService : IDocumentImportService
{
    public ImportedDocument? Document { get; set; }
    public string? LastPath { get; private set; }

    public bool IsSupported(string path) => true;

    public Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default)
    {
        LastPath = path;
        return Task.FromResult(Document
            ?? throw new InvalidOperationException("La prueba no configuró Document."));
    }
}

/// <summary>
/// Aplicación real de la consola cableada con dobles: registro real de
/// comandos, consola falsa y servicios reales sobre un reproductor y un
/// catálogo falsos. No inicializa SAPI ni toca audio.
/// </summary>
internal sealed class CliTestHost
{
    public FakeConsole Console { get; } = new();
    public FakePlayback Playback { get; } = new();
    public FakeVoiceCatalog Voices { get; } = new();
    public FakeDocumentImportService Documents { get; } = new();
    public CliPlaybackCoordinator Coordinator { get; } = new();
    public CliPlaybackService PlaybackService { get; }
    public CliApplication Application { get; }

    public CliTestHost(CliCommandRegistry? registry = null, TimeSpan? playbackTimeout = null)
    {
        var session = new PlaybackSession(Playback, Console.Out,
            playbackTimeout ?? TimeSpan.FromSeconds(5));
        PlaybackService = new CliPlaybackService(Playback, session, Coordinator, Console);
        var reading = new CliReadingService(
            new ReadingCoordinator(new TextProcessor(), new CodeReadingEngine(), Playback),
            Documents, PlaybackService, Console);
        var voices = new CliVoiceService(Voices, Console);
        Application = new CliApplication(Console, registry ?? CliCommandRegistry.CreateDefault(),
            reading, PlaybackService, voices);
    }

    public Task<bool> DispatchAsync(params string[] args) =>
        Application.DispatchAsync(args);

    public static VoiceAvailability Voice(string id, string name, string culture = "es-ES") =>
        new(new SpeechVoice(id, name, culture, $"{name} ({culture})", IsOffline: true),
            EngineId: "sapi", IsAvailableOffline: true);
}
