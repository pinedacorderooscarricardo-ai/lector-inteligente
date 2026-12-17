using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.IO;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Core.TextProcessing;
using Lector.Infrastructure.Composition;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Cli;

/// <summary>
/// Interfaz de línea de comandos del Lector Inteligente. Reutiliza el núcleo real
/// (ReadingCoordinator, TextProcessor, CodeReadingEngine, DocumentImportAdapter) y el
/// reproductor continuo del proyecto, con SAPI de Windows como motor de voz local.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Program
{
    private static SapiSpeechEngine _engine = null!;
    private static DirectSpeechPlaybackEngine _playback = null!;
    private static PlaybackSession _session = null!;
    private static ReadingCoordinator _coordinator = null!;
    // Dueño del almacén SQLite y de los servicios comunes del composition root.
    private static LectorServices? _services;
    private static IVoiceCatalog _voiceCatalog = null!;
    private static IDocumentImportService _documentImportService = null!;
    private static readonly CliPlaybackCoordinator PlaybackCoordinator = new();
    private static readonly IDiagnosticsSink _diagnostics = new ConsoleDiagnosticsSink();
    // Preferencias que se conservan entre comandos (voz, velocidad y volumen).
    private static readonly CliState PersistentState = new();
    // Estado del comando en curso; se recrea en cada DispatchAsync.
    private static CliState State = new();

    private static async Task<int> Main(string[] args)
    {
        // La síntesis usa SAPI 5 (System.Speech), disponible solo en Windows. El TFM
        // sigue siendo net10.0 para que el proyecto compile y sus pruebas corran en
        // cualquier SO; el guard evita un fallo opaco al ejecutar en otra plataforma.
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine(
                "Lector Inteligente (CLI) usa la voz SAPI de Windows y solo puede ejecutarse en Windows.");
            return 1;
        }

        try
        {
            ConfigureConsole();
            Initialize();

            if (args.Length == 0)
            {
                PrintBanner();
                await InteractiveAsync().ConfigureAwait(false);
                return 0;
            }

            return await DispatchAsync(args).ConfigureAwait(false) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {UserFacingErrors.Describe(ex)}");
            return 1;
        }
        finally
        {
            await CleanupAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Libera todos los recursos del proceso aunque falle uno de los pasos. Un
    /// error de limpieza se registra en stderr/diagnóstico, pero nunca se propaga
    /// desde el finally (ocultaría el error original de Main) ni impide liberar
    /// el resto de recursos.
    /// </summary>
    private static async Task CleanupAsync()
    {
        await RunCleanupStepsAsync(new (string Message, Func<Task> Step)[]
        {
            ("No se pudo detener la reproducción en curso.", async () =>
            {
                if (_playback is not null && PlaybackCoordinator.IsBusy)
                    await PlaybackCoordinator.StopAsync(() => _playback.StopAsync()).ConfigureAwait(false);
            }),
            ("No se pudo liberar el reproductor.", async () =>
            {
                if (_playback is not null)
                    await _playback.DisposeAsync().ConfigureAwait(false);
            }),
            // El reproductor ya no libera sus dependencias inyectadas: el composition
            // root de la CLI es el único dueño del motor SAPI y lo libera al final.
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

    /// <summary>
    /// Ejecuta todos los pasos de limpieza aunque alguno falle y reporta cada
    /// error sin propagarlo: un fallo de cierre no puede ocultar la causa
    /// original ni impedir liberar los recursos restantes. Es interno para que
    /// las pruebas puedan verificar la secuencia sin depender del proceso real.
    /// </summary>
    internal static async Task RunCleanupStepsAsync(
        IEnumerable<(string Message, Func<Task> Step)> steps,
        Action<string, Exception> report)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(report);

        foreach (var (message, step) in steps)
        {
            try { await step().ConfigureAwait(false); }
            catch (Exception ex) { report(message, ex); }
        }
    }

    private static void ReportCleanupError(string message, Exception ex)
    {
        var detail = $"{message} {UserFacingErrors.Describe(ex)}";
        try
        {
            _diagnostics.Log(DiagnosticLevel.Error, nameof(Program), detail, ex);
        }
        catch (Exception logError)
        {
            try
            {
                Console.Error.WriteLine($"{detail} (además falló el diagnóstico: {logError.Message})");
            }
            catch (Exception)
            {
                // El cierre del proceso no puede fallar por informar del fallo.
            }
        }
    }

    private static void ConfigureConsole()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = Encoding.UTF8;
        }
        catch (IOException) { /* consola redirigida: se conserva la codificación del sistema */ }
    }

    private static void Initialize()
    {
        _engine = new SapiSpeechEngine();
        // El reproductor y el catálogo comparten la reserva por motor: la consola
        // tampoco puede probar o cambiar la voz mientras está leyendo.
        var engineCoordinator = new SpeechEngineCoordinator();
        _playback = new DirectSpeechPlaybackEngine(_engine, coordinator: engineCoordinator,
            diagnostics: _diagnostics);
        _playback.ErrorOccurred += (_, error) =>
            Console.Error.WriteLine($"[aviso de {error.EngineId}] {error.Message}");

        var dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lector", "lector.db");
        _services = LectorComposition.Create(dbPath, _engine, _playback, engineCoordinator, _diagnostics);
        _voiceCatalog = _services.VoiceCatalog;
        _documentImportService = _services.Documents;
        _coordinator = _services.Reading;
        _session = new PlaybackSession(_playback, Console.Out, TimeSpan.FromMinutes(30));
    }

    private static void PrintBanner()
    {
        Console.WriteLine("==============================================");
        Console.WriteLine("  Lector Inteligente - consola (sin conexion)");
        Console.WriteLine("==============================================");
        Console.WriteLine("Escribe 'ayuda' para ver los comandos y 'salir' para terminar.");
        Console.WriteLine();
    }

    private static async Task InteractiveAsync()
    {
        while (true)
        {
            Console.Write("Lector> ");
            var line = Console.ReadLine();
            if (line is null)
            {
                await StopPlaybackAsync().ConfigureAwait(false);
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var tokens = CliCommandLine.SplitCommandLine(line);
            if (tokens.Count == 0)
                continue;

            var command = tokens[0].ToLowerInvariant();
            if (command is "salir" or "exit" or "q")
            {
                await StopPlaybackAsync().ConfigureAwait(false);
                break;
            }

            try
            {
                await DispatchAsync(tokens.ToArray(), interactive: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {UserFacingErrors.Describe(ex)}");
            }
        }
    }

    private static async Task<bool> DispatchAsync(string[] args, bool interactive = false)
    {
        // Cada comando empieza con un estado limpio: solo sobreviven la voz,
        // la velocidad y el volumen; opciones como --codigo o --guardar no se
        // filtran al comando siguiente.
        State = CliState.From(PersistentState);
        try
        {
        var tokens = CliCommandLine.ParseOptions(args, State,
            message => Console.Error.WriteLine(message));
        if (!string.IsNullOrWhiteSpace(State.PendingVoice))
        {
            await SelectVoiceAsync(State.PendingVoice).ConfigureAwait(false);
            State.PendingVoice = null;
        }
        if (tokens.Count == 0)
        {
            PrintHelp();
            return true;
        }

        var command = tokens[0].ToLowerInvariant();
        var rest = tokens.Skip(1).ToArray();

        switch (command)
        {
            case "ayuda" or "help" or "-h" or "--help":
                PrintHelp();
                return true;

            case "leer" or "read":
                if (rest.Length == 0) return MissingArgument("leer", "<texto>");
                await ReadAsync(string.Join(' ', rest), interactive).ConfigureAwait(false);
                return true;

            case "preparar" or "prepare":
                if (rest.Length == 0) return MissingArgument("preparar", "<texto>");
                var previousSpeak = State.Speak;
                State.Speak = false;
                try { await ReadAsync(string.Join(' ', rest), interactive).ConfigureAwait(false); }
                finally { State.Speak = previousSpeak; }
                return true;

            case "archivo" or "importar" or "file":
                if (rest.Length == 0) return MissingArgument("archivo", "<ruta>");
                await ReadFileAsync(rest[0], interactive).ConfigureAwait(false);
                return true;

            case "voces" or "voices":
                await ListVoicesAsync().ConfigureAwait(false);
                return true;

            case "voz" or "voice":
                if (rest.Length == 0) return MissingArgument("voz", "<nombre>");
                await SelectVoiceAsync(string.Join(' ', rest)).ConfigureAwait(false);
                return true;

            case "velocidad" or "rate":
                if (rest.Length == 0) return MissingArgument("velocidad", "<0.5 a 2.0>");
                if (double.TryParse(rest[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) &&
                    rate is >= 0.5 and <= 2.0)
                {
                    State.Rate = rate;
                    Console.WriteLine($"Velocidad: {rate.ToString("0.00", CultureInfo.InvariantCulture)}x");
                }
                else Console.Error.WriteLine("La velocidad debe estar entre 0.5 y 2.0.");
                return true;

            case "volumen" or "volume":
                if (rest.Length == 0) return MissingArgument("volumen", "<0 a 100>");
                if (int.TryParse(rest[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var volume) &&
                    volume is >= 0 and <= 100)
                {
                    State.Volume = volume / 100.0;
                    Console.WriteLine($"Volumen: {volume}%");
                }
                else Console.Error.WriteLine("El volumen debe estar entre 0 y 100.");
                return true;

            case "pausa" or "pause":
                if (_playback.State is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Preparing)
                {
                    await _playback.PauseAsync().ConfigureAwait(false);
                    Console.WriteLine("Pausa solicitada (se aplica al terminar el fragmento actual).");
                }
                else Console.WriteLine("No hay una lectura en curso.");
                return true;

            case "reanudar" or "resume":
                if (_playback.State == PlaybackState.Paused)
                {
                    await _playback.ResumeAsync().ConfigureAwait(false);
                    Console.WriteLine("Lectura reanudada.");
                }
                else Console.WriteLine("La lectura no está en pausa.");
                return true;

            case "detener" or "stop":
                if (PlaybackCoordinator.IsBusy)
                {
                    await StopPlaybackAsync().ConfigureAwait(false);
                    Console.WriteLine("Lectura detenida.");
                }
                else Console.WriteLine("No hay una lectura en curso.");
                return true;

            case "estado" or "status":
                Console.WriteLine(CliStatusFormatter.Format(_playback.CurrentStatus));
                return true;

            case "salir" or "exit":
                return true;

            default:
                Console.Error.WriteLine($"Comando desconocido: '{command}'.");
                PrintHelp();
                return false;
        }
        }
        finally
        {
            PersistentState.VoiceId = State.VoiceId;
            PersistentState.Rate = State.Rate;
            PersistentState.Volume = State.Volume;
        }
    }

    private static bool MissingArgument(string command, string argument)
    {
        Console.Error.WriteLine($"Uso: {command} {argument}");
        return false;
    }

    private static async Task ReadAsync(string text, bool interactive, string? fileName = null,
        bool forceCodeFromFile = false)
    {
        var textOptions = new TextProcessingOptions
        {
            Culture = State.Culture,
            SymbolMode = State.SymbolMode,
            NumberMode = State.NumberMode,
            EmojiMode = State.EmojiMode
        };
        var codeOptions = new CodeReadingOptions
        {
            Mode = State.CodeMode,
            Culture = State.Culture,
            SymbolMode = State.SymbolMode,
            // La extensión del archivo importado es evidencia de detección; el
            // lenguaje forzado (--lenguaje), si lo hay, manda sobre ella.
            FileName = fileName,
            Language = State.Language
        };

        // --texto manda siempre; --codigo, --lenguaje o un archivo que el
        // importador clasifica como código fuerzan el modo código. El resto
        // queda en Auto (detección por contenido y extensión).
        var kind = State.ForceText
            ? ReadingInputKind.PlainText
            : State.ForceCode || State.Language is not null || forceCodeFromFile
                ? ReadingInputKind.Code
                : ReadingInputKind.Auto;

        var request = new ReadingRequest(
            text,
            kind,
            State.CodeMode,
            textOptions,
            codeOptions);

        var prepared = await _coordinator.PrepareAsync(request).ConfigureAwait(false);

        Console.WriteLine();
        Console.WriteLine($"== Texto hablado [{prepared.DetectedLanguage}, {(prepared.WasCode ? "código" : "texto")}] ==");
        Console.WriteLine(prepared.SpokenText);
        if (prepared.Notes.Count > 0)
        {
            Console.WriteLine("-- Notas: " + string.Join(" | ", prepared.Notes.Select(n => $"{n.Code}: {n.Message}")));
        }
        Console.WriteLine();

        if (!string.IsNullOrWhiteSpace(State.SavePath))
        {
            // Atómico: un corte a mitad nunca deja el archivo de destino truncado.
            await AtomicFile.WriteAllTextAsync(State.SavePath, prepared.SpokenText, Encoding.UTF8)
                .ConfigureAwait(false);
            Console.WriteLine($"Texto guardado en: {State.SavePath}");
        }

        if (State.Speak && !string.IsNullOrWhiteSpace(prepared.SpokenText))
        {
            // La petición se crea ahora: si otro comando cambia State mientras
            // suena el audio, la lectura en curso conserva sus preferencias.
            var playbackRequest = CreatePlaybackRequest(prepared.SpokenText);
            if (!interactive)
            {
                await PlayAsync(playbackRequest).ConfigureAwait(false);
            }
            else if (PlaybackCoordinator.TryStart(() => RunInteractivePlaybackAsync(playbackRequest)))
            {
                Console.WriteLine("Reproduciendo en segundo plano. Usa 'pausa', 'reanudar', 'detener' o 'estado'.");
            }
            else
            {
                Console.WriteLine("Ya hay una lectura en curso. Usa 'detener' o espera a que termine.");
            }
        }
    }

    private static async Task ReadFileAsync(string path, bool interactive)
    {
        if (!Path.IsPathRooted(path))
            path = Path.GetFullPath(path);

        var document = await _documentImportService.ImportAsync(path).ConfigureAwait(false);
        Console.WriteLine($"Documento: {document.Title} | formato: {document.Format} | " +
                          $"{(document.IsCode ? "código" : "texto")} | {document.Content.Length} caracteres");
        await ReadAsync(document.Content, interactive, document.Title, document.IsCode)
            .ConfigureAwait(false);
    }

    private static async Task RunInteractivePlaybackAsync(PlaybackRequest request)
    {
        try
        {
            await PlayAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error de reproducción: {UserFacingErrors.Describe(ex)}");
        }
    }

    private static async Task StopPlaybackAsync()
    {
        await PlaybackCoordinator.StopAsync(() => _playback.StopAsync()).ConfigureAwait(false);
        // Si la lectura en segundo plano falló, aflorar su excepción real (la
        // tarea fallida que retiene el coordinador) en vez de salir o detener en
        // silencio como si hubiera terminado bien. InteractiveAsync y Main ya
        // traducen la excepción con UserFacingErrors al mostrarla.
        await PlaybackCoordinator.WaitAsync().ConfigureAwait(false);
    }

    private static PlaybackRequest CreatePlaybackRequest(string spokenText) =>
        new(
            spokenText,
            State.VoiceId,
            State.Rate,
            State.Volume,
            Pitch: 1.0,
            Culture: null,
            MaxFragmentLength: 900,
            PrefetchFragments: 2);

    private static async Task PlayAsync(PlaybackRequest request)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true; // el programa debe terminar por su propio flujo, no por el SIGINT
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            await _session.PlayAsync(request, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task ListVoicesAsync()
    {
        var voices = await _voiceCatalog.GetVoicesAsync().ConfigureAwait(false);
        if (voices.Count == 0)
        {
            Console.WriteLine("No hay voces SAPI instaladas en este equipo.");
            return;
        }
        Console.WriteLine("Voces instaladas (SAPI):");
        foreach (var voice in voices)
            Console.WriteLine($"  - {voice.Voice.DisplayName} [{voice.Voice.Gender}]" +
                $"{(voice.Voice.Id == State.VoiceId ? "  <-- activa" : "")} [{voice.State}]");
        Console.WriteLine("Las voces marcadas [RequiresInternet] requieren conexión; " +
            "las [VerifiedOffline] funcionan sin Internet.");
    }

    private static async Task SelectVoiceAsync(string name)
    {
        var voices = await _voiceCatalog.GetVoicesAsync().ConfigureAwait(false);
        var match = voices.FirstOrDefault(v =>
            v.Voice.Id.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            v.Voice.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            v.Voice.Culture.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            Console.Error.WriteLine($"No se encontró la voz '{name}'. Usa 'voces' para listarlas.");
            return;
        }
        await _voiceCatalog.SelectAvailableAsync(match, requireVerified: false,
            persist: false).ConfigureAwait(false);
        // CliState sigue siendo el dueño de la persistencia en la consola.
        State.VoiceId = match.Voice.Id;
        Console.WriteLine($"Voz seleccionada: {match.Voice.DisplayName}");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Uso: Lector [comando] [opciones]

            Comandos:
              leer <texto>          Procesa el texto con el motor lingüístico y lo lee en voz alta
              preparar <texto>      Muestra el texto hablado sin reproducir audio
              archivo <ruta>        Importa un documento (TXT/MD/código/PDF/DOCX/EPUB/RTF) y lo lee
              voces                 Lista las voces SAPI instaladas (sin conexión)
              voz <nombre>          Selecciona una voz por nombre o idioma
              velocidad <n>         Velocidad de 0.5 a 2.0 (1.0 = normal)
              volumen <n>           Volumen de 0 a 100
              pausa | reanudar      Controla la reproducción en curso
              detener               Detiene la reproducción
              estado                Muestra el estado del reproductor
              ayuda                 Muestra esta ayuda
              salir                 Termina el programa (en modo interactivo)

            Opciones:
              -n, --sin-hablar        No reproducir audio (solo mostrar el texto hablado)
                  --codigo            Forzar interpretación como código fuente
                  --texto             Forzar lectura como texto plano
                  --modo-codigo <natural|explicacion|tecnico>
                  --cultura <es|en>
                  --simbolos <omitir|interpretar|literal|verbatim>
                  --numeros <contextual|digitos|verbatim>
                  --emojis <omitir|interpretar>
                  --voz <nombre>      Selecciona la voz (persiste entre comandos)
                  --velocidad <n>     Velocidad (persiste entre comandos)
                  --volumen <n>       Volumen (persiste entre comandos)
                  --guardar <ruta>    Guarda el texto hablado en un archivo
                  --lenguaje <id>     Fuerza el lenguaje de programación (p. ej. python, csharp)

            Ejemplos:
              Lector leer "Hola, 123 worlds 😀"
              Lector preparar "El precio es 25,50 €"
              Lector archivo ejemplo.cs --sin-hablar
              Lector --voz "Elvira" --velocidad 1.2 leer "Buenos días"
            """);
    }

}
