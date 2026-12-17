using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lector.Core.Speech;

namespace Lector.Integration.Support;

/// <summary>Entrada de evidencia de una ejecución (FASE J del prompt de integración).</summary>
public sealed record EvidenceEntry
{
    public string RunId { get; init; } = string.Empty;
    public string Scenario { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string OsVersion { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public string ProviderId { get; init; } = string.Empty;
    public string? VoiceId { get; init; }
    public string DateUtc { get; init; } = string.Empty;
    public string Result { get; init; } = string.Empty;
    public string? Exception { get; init; }
    public double DurationMs { get; init; }
    public IReadOnlyList<string> Logs { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Artifacts { get; init; } = Array.Empty<string>();
    public string? Notes { get; init; }
}

/// <summary>
/// Registro y trazabilidad de cada escenario de integración: identificador de
/// ejecución, plataforma/SO, versión de app, proveedor, voz, fecha, resultado,
/// excepción, duración, registros y artefactos. Los datos se escriben como JSONL
/// en un directorio por ejecución (por defecto
/// <c>tests/artifacts/integracion/&lt;runId&gt;</c>; configurable con
/// <c>LECTOR_EVIDENCE_DIR</c> y <c>LECTOR_RUN_ID</c>).
///
/// Política de almacenamiento controlada: solo textos sintéticos de prueba (nunca
/// documentos del usuario), como máximo 32 MB de audio por ejecución, se conservan
/// las 10 ejecuciones más recientes y el WAV se guarda solo cuando el escenario lo
/// pide explícitamente. El audio guardado no sale de la máquina.
/// </summary>
public static class Evidence
{
    private static readonly Lazy<EvidenceWriter> Shared = new(() => new EvidenceWriter(), isThreadSafe: true);

    public static EvidenceWriter Writer => Shared.Value;
    public static string RunId => Writer.RunId;
    public static string RunDirectory => Writer.Directory;

    public static async Task RunAsync(string scenario, Func<ScenarioScope, Task> body,
        string? providerId = null, string? voiceId = null, string? notes = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        using var scope = BeginScenario(scenario, providerId, voiceId, notes);
        try
        {
            await body(scope).ConfigureAwait(false);
            scope.Complete();
        }
        catch (Exception ex)
        {
            scope.Fail(ex);
            throw;
        }
    }

    public static void Run(string scenario, Action<ScenarioScope> body,
        string? providerId = null, string? voiceId = null, string? notes = null) =>
        RunAsync(scenario, scope =>
        {
            body(scope);
            return Task.CompletedTask;
        }, providerId, voiceId, notes).GetAwaiter().GetResult();

    public static ScenarioScope BeginScenario(string scenario, string? providerId = null,
        string? voiceId = null, string? notes = null) =>
        new(Writer, scenario, providerId, voiceId, notes);
}

/// <summary>Ámbito de un escenario: recoge logs/artefactos y persiste al disponerse.</summary>
public sealed class ScenarioScope : IDisposable
{
    private readonly EvidenceWriter _writer;
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly List<string> _logs = new();
    private readonly List<string> _artifacts = new();
    private readonly object _sync = new();
    private bool _completed;
    private bool _disposed;
    private Exception? _failure;
    private string? _skipReason;
    private string? _providerId;
    private string? _voiceId;
    private string? _notes;

    internal ScenarioScope(EvidenceWriter writer, string scenario, string? providerId,
        string? voiceId, string? notes)
    {
        _writer = writer;
        Scenario = scenario;
        _providerId = providerId;
        _voiceId = voiceId;
        _notes = notes;
    }

    public string Scenario { get; }

    public void SetProvider(string? providerId)
    {
        lock (_sync) _providerId = providerId;
    }

    public void SetVoice(string? voiceId)
    {
        lock (_sync) _voiceId = voiceId;
    }

    public void SetNotes(string? notes)
    {
        lock (_sync) _notes = notes;
    }

    public void Log(string message)
    {
        lock (_sync) _logs.Add(message);
    }

    public void Log(string key, object? value) => Log($"{key}={value}");

    /// <summary>Persiste un WAV como evidencia si no se supera el tope por ejecución.</summary>
    public string? SaveAudio(string name, byte[] wav)
    {
        var relative = _writer.SaveAudio(name, wav);
        if (relative is not null)
        {
            lock (_sync) _artifacts.Add(relative);
        }

        return relative;
    }

    public void AttachArtifact(string relativePath)
    {
        lock (_sync) _artifacts.Add(relativePath);
    }

    public void Complete()
    {
        lock (_sync) _completed = true;
    }

    /// <summary>
    /// Declara el escenario como omitido (no ejecutado) con su motivo: nunca se
    /// registra como superado algo que no llegó a comprobarse. xUnit 2 no permite
    /// omitir dinámicamente desde el cuerpo de la prueba, así que el cuerpo
    /// termina sin lanzar y la evidencia queda como «Skipped».
    /// </summary>
    public void Skip(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (_sync)
        {
            _skipReason = reason;
            _completed = true;
        }
    }

    public void Fail(Exception exception)
    {
        lock (_sync)
        {
            _failure = exception;
            _completed = false;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        var exception = _failure;
        var entry = new EvidenceEntry
        {
            RunId = _writer.RunId,
            Scenario = Scenario,
            Platform = _writer.Platform,
            OsVersion = _writer.OsVersion,
            AppVersion = _writer.AppVersion,
            ProviderId = _providerId ?? string.Empty,
            VoiceId = _voiceId,
            DateUtc = DateTimeOffset.UtcNow.ToString("O"),
            Result = _skipReason is not null ? "Skipped" : _completed && exception is null ? "Passed" : "Failed",
            Exception = exception is null ? null : $"{exception.GetType().FullName}: {exception.Message}",
            DurationMs = (DateTimeOffset.UtcNow - _started).TotalMilliseconds,
            Logs = _logs.ToArray(),
            Artifacts = _artifacts.ToArray(),
            Notes = _skipReason is null ? _notes
                : string.IsNullOrWhiteSpace(_notes) ? $"OMITIDA: {_skipReason}" : $"{_notes} OMITIDA: {_skipReason}"
        };
        _writer.Write(entry);
    }
}

/// <summary>Escritor de evidencia por ejecución (JSONL + run.json + audio acotado).</summary>
public sealed class EvidenceWriter
{
    private const long MaxAudioBytesPerRun = 32L * 1024 * 1024;
    private const int KeepRuns = 10;
    private readonly object _sync = new();
    private readonly JsonSerializerOptions _json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };
    private readonly string _evidenceJsonl;
    private readonly string _audioDirectory;
    private long _audioBytes;

    internal EvidenceWriter()
    {
        var now = DateTimeOffset.Now;
        var requestedRunId = Environment.GetEnvironmentVariable("LECTOR_RUN_ID");
        RunId = string.IsNullOrWhiteSpace(requestedRunId)
            ? $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}"
            : requestedRunId.Trim();

        var root = Environment.GetEnvironmentVariable("LECTOR_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            var repoRoot = FindRepoRoot();
            if (repoRoot is not null)
            {
                root = Path.Combine(repoRoot, "tests", "artifacts", "integracion", RunId);
            }
            else
            {
                // En dispositivo (Android) no hay raíz de repositorio: se guarda en
                // el almacenamiento local de la app para extraerlo luego con adb.
                var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(baseDir))
                    baseDir = AppContext.BaseDirectory;
                root = Path.Combine(baseDir, "LectorIntegration", "artifacts", "integracion", RunId);
            }
        }

        Directory = Path.GetFullPath(root);
        _audioDirectory = Path.Combine(Directory, "audio");
        System.IO.Directory.CreateDirectory(Directory);
        _evidenceJsonl = Path.Combine(Directory, "evidence.jsonl");
        CleanupOldRuns(Path.GetDirectoryName(Directory));

        Platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "Linux"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macOS"
            : RuntimeInformation.OSDescription;
        OsVersion = RuntimeInformation.OSDescription;
        AppVersion = ResolveAppVersion();

        var metadata = new
        {
            runId = RunId,
            startedUtc = now.ToUniversalTime().ToString("O"),
            platform = Platform,
            osVersion = OsVersion,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            framework = RuntimeInformation.FrameworkDescription,
            appVersion = AppVersion,
            machine = Environment.MachineName,
            storagePolicy = new
            {
                maxAudioBytesPerRun = MaxAudioBytesPerRun,
                keepRuns = KeepRuns,
                syntheticTextOnly = true,
                note = "Evidencia local de pruebas de integración; no contiene documentos del usuario."
            }
        };
        File.WriteAllText(Path.Combine(Directory, "run.json"),
            JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(Directory, "policy.txt"),
            "Política de almacenamiento de evidencias de integración:\n" +
            "- Directorio: tests/artifacts/integracion/<runId> (o LECTOR_EVIDENCE_DIR).\n" +
            "- Solo textos sintéticos de prueba; nunca documentos ni datos del usuario.\n" +
            $"- Tope de audio por ejecución: {MaxAudioBytesPerRun / (1024 * 1024)} MB.\n" +
            $"- Retención: últimas {KeepRuns} ejecuciones bajo tests/artifacts/integracion.\n" +
            "- El audio no se sube a servicios externos.\n",
            new UTF8Encoding(false));
    }

    public string RunId { get; }
    public string Directory { get; }
    public string Platform { get; }
    public string OsVersion { get; }
    public string AppVersion { get; }

    internal void Write(EvidenceEntry entry)
    {
        var line = JsonSerializer.Serialize(entry, _json);
        lock (_sync)
        {
            File.AppendAllText(_evidenceJsonl, line + Environment.NewLine, new UTF8Encoding(false));
        }
    }

    internal string? SaveAudio(string name, byte[] wav)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Nombre de audio vacío.", nameof(name));
        if (Environment.GetEnvironmentVariable("LECTOR_SAVE_AUDIO") == "0")
            return null;

        lock (_sync)
        {
            if (_audioBytes + wav.Length > MaxAudioBytesPerRun)
                return null;
            _audioBytes += wav.Length;
        }

        System.IO.Directory.CreateDirectory(_audioDirectory);
        var safe = new StringBuilder();
        foreach (var ch in name)
            safe.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        var fileName = safe.ToString();
        if (!fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            fileName += ".wav";
        var path = Path.Combine(_audioDirectory, fileName);
        File.WriteAllBytes(path, wav);
        return Path.Combine("audio", fileName);
    }

    private static string ResolveAppVersion()
    {
        var core = typeof(SpeechPlaybackEngine).Assembly;
        var informational = core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var assemblyVersion = core.GetName().Version?.ToString() ?? "desconocida";
        return string.IsNullOrWhiteSpace(informational)
            ? $"Lector {assemblyVersion} (ApplicationDisplayVersion 1.0)"
            : $"Lector {informational} (ApplicationDisplayVersion 1.0)";
    }

    private static string? FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LectorInteligente.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        return null;
    }

    private static void CleanupOldRuns(string? parent)
    {
        if (string.IsNullOrWhiteSpace(parent) || !System.IO.Directory.Exists(parent))
            return;
        try
        {
            var runs = new DirectoryInfo(parent).GetDirectories()
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .Skip(KeepRuns)
                .ToArray();
            foreach (var run in runs)
            {
                try { run.Delete(recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
