using System.Runtime.Versioning;
using Lector.Cli.Commands;
using Lector.Cli.Presentation;
using Lector.Cli.Services;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Infrastructure.Composition;
using Lector.Infrastructure.Storage;
using Lector.Shared.Errors;

namespace Lector.Cli;

/// <summary>
/// Composition root de la consola: construye el grafo (motor SAPI, reproductor,
/// almacén, comandos, aplicación) y posee los recursos del proceso. La limpieza
/// libera en orden inverso y nunca propaga un fallo de cierre.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CliRuntime : IAsyncDisposable
{
    private readonly SystemCliConsole _console = new();
    private readonly ConsoleDiagnosticsSink _diagnostics = new(
        ConsoleDiagnosticsSink.IsDetailedRequested(
            Environment.GetEnvironmentVariable(ConsoleDiagnosticsSink.DetailedEnvironmentVariable)));
    private SapiSpeechEngine? _engine;
    private DirectSpeechPlaybackEngine? _playbackEngine;
    private LectorServices? _services;
    private CliPlaybackService? _playbackService;
    private CliApplication? _application;

    /// <summary>Ejecuta la CLI; con cero argumentos entra en modo interactivo.</summary>
    public async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Initialize();

        if (args.Length == 0)
        {
            await _application!.RunInteractiveAsync().ConfigureAwait(false);
            return CliExitCodes.Success;
        }
        return await _application!.RunAsync(args).ConfigureAwait(false);
    }

    private void Initialize()
    {
        _engine = new SapiSpeechEngine();
        // El reproductor y el catálogo comparten la reserva por motor: la consola
        // tampoco puede probar o cambiar la voz mientras está leyendo.
        var engineCoordinator = new SpeechEngineCoordinator();
        _playbackEngine = new DirectSpeechPlaybackEngine(_engine, coordinator: engineCoordinator,
            diagnostics: _diagnostics);
        _playbackEngine.ErrorOccurred += (_, error) =>
            _console.Error.WriteLine($"[aviso de {error.EngineId}] {error.Message}");

        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lector");
        var dbPath = Path.Combine(dataDirectory, "lector.db");
        // La consola también cifra: la clave queda protegida con DPAPI del usuario.
        var keyProvider = new DpapiStorageKeyProvider(Path.Combine(dataDirectory, "lector.key"));
        _services = LectorComposition.Create(dbPath, _engine, _playbackEngine, engineCoordinator,
            _diagnostics, keyProvider);

        var timeout = PlaybackSession.ResolveTimeout(
            Environment.GetEnvironmentVariable(PlaybackSession.TimeoutEnvironmentVariable));
        var session = new PlaybackSession(_playbackEngine, _console.Out, timeout);
        _playbackService = new CliPlaybackService(_playbackEngine, session,
            new CliPlaybackCoordinator(), _console);
        var reading = new CliReadingService(_services.Reading, _services.Documents,
            _playbackService, _console);
        var voices = new CliVoiceService(_services.VoiceCatalog, _console);
        _application = new CliApplication(_console, CliCommandRegistry.CreateDefault(), reading,
            _playbackService, voices);
    }

    /// <summary>
    /// Libera todos los recursos del proceso aunque falle uno de los pasos. Un
    /// error de limpieza se registra en stderr/diagnóstico, pero nunca se propaga
    /// ni impide liberar el resto (ocultaría el error original de la ejecución).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await Program.RunCleanupStepsAsync(new (string Message, Func<Task> Step)[]
        {
            ("No se pudo detener la reproducción en curso.", async () =>
            {
                if (_playbackService is { IsBusy: true })
                    await _playbackService.StopAndWaitAsync().ConfigureAwait(false);
            }),
            ("No se pudo liberar el reproductor.", async () =>
            {
                if (_playbackEngine is not null)
                    await _playbackEngine.DisposeAsync().ConfigureAwait(false);
            }),
            // El reproductor ya no libera sus dependencias inyectadas: este
            // composition root es el único dueño del motor SAPI y lo libera al final.
            ("No se pudo liberar el motor de voz.", async () =>
            {
                if (_engine is not null)
                    await _engine.DisposeAsync().ConfigureAwait(false);
            }),
            // LectorServices posee el almacén SQLite y su cola de escritura.
            ("No se pudieron liberar los servicios de la CLI.", () =>
            {
                _services?.Dispose();
                return Task.CompletedTask;
            }),
            ("No se pudieron limpiar los pools de SQLite.", () =>
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                return Task.CompletedTask;
            })
        }, ReportCleanupError).ConfigureAwait(false);
    }

    private void ReportCleanupError(string message, Exception ex)
    {
        var detail = $"{message} {UserFacingErrors.Describe(ex)}";
        try
        {
            _diagnostics.Log(DiagnosticLevel.Error, nameof(CliRuntime), detail, ex);
        }
        catch (Exception logError)
        {
            try
            {
                Console.Error.WriteLine(
                    $"{detail} (además falló el diagnóstico: {logError.Message})");
            }
            catch (Exception)
            {
                // El cierre del proceso no puede fallar por informar del fallo.
            }
        }
    }
}
