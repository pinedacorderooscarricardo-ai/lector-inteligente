using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.IO;
using Lector.Core.Reading;
using Lector.Shared.Enums;

namespace Lector.Cli.Services;

/// <summary>
/// Casos de uso de lectura de la consola: prepara el texto con el núcleo,
/// muestra el resultado, guarda el texto hablado si se pidió y delega la
/// reproducción en <see cref="CliPlaybackService"/>. No implementa síntesis ni
/// cola de audio: usa el motor real del proyecto.
/// </summary>
public sealed class CliReadingService
{
    private readonly ReadingCoordinator _coordinator;
    private readonly IDocumentImportService _documents;
    private readonly CliPlaybackService _playback;
    private readonly Presentation.ICliConsole _console;

    public CliReadingService(ReadingCoordinator coordinator, IDocumentImportService documents,
        CliPlaybackService playback, Presentation.ICliConsole console)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    /// <summary>
    /// Prepara y presenta un texto; lo reproduce si el estado lo permite.
    /// <paramref name="fileName"/> y <paramref name="forceCodeFromFile"/> solo
    /// llegan desde la importación de documentos.
    /// </summary>
    public async Task<PlaybackResult?> ReadTextAsync(string text, CliState state, bool interactive,
        string? fileName = null, bool forceCodeFromFile = false)
    {
        ArgumentNullException.ThrowIfNull(state);

        var textOptions = new TextProcessingOptions
        {
            Culture = state.Culture,
            SymbolMode = state.SymbolMode,
            NumberMode = state.NumberMode,
            EmojiMode = state.EmojiMode
        };
        var codeOptions = new CodeReadingOptions
        {
            Mode = state.CodeMode,
            Culture = state.Culture,
            SymbolMode = state.SymbolMode,
            // La extensión del archivo importado es evidencia de detección; el
            // lenguaje forzado (--lenguaje), si lo hay, manda sobre ella.
            FileName = fileName,
            Language = state.Language
        };

        // --texto manda siempre; --codigo, --lenguaje o un archivo que el
        // importador clasifica como código fuerzan el modo código. El resto
        // queda en Auto (detección por contenido y extensión).
        var kind = state.ForceText
            ? ReadingInputKind.PlainText
            : state.ForceCode || state.Language is not null || forceCodeFromFile
                ? ReadingInputKind.Code
                : ReadingInputKind.Auto;

        var request = new ReadingRequest(text, kind, state.CodeMode, textOptions, codeOptions);
        var prepared = await _coordinator.PrepareAsync(request).ConfigureAwait(false);

        _console.WriteLine();
        _console.WriteLine($"== Texto hablado [{prepared.DetectedLanguage}, {(prepared.WasCode ? "código" : "texto")}] ==");
        _console.WriteLine(prepared.SpokenText);
        if (prepared.Notes.Count > 0)
        {
            _console.WriteLine("-- Notas: " + string.Join(" | ",
                prepared.Notes.Select(note => $"{note.Code}: {note.Message}")));
        }
        _console.WriteLine();

        if (!string.IsNullOrWhiteSpace(state.SavePath))
        {
            // Atómico: un corte a mitad nunca deja el archivo de destino truncado.
            await AtomicFile.WriteAllTextAsync(state.SavePath, prepared.SpokenText, Encoding.UTF8)
                .ConfigureAwait(false);
            _console.WriteLine($"Texto guardado en: {state.SavePath}");
        }

        if (!state.Speak || string.IsNullOrWhiteSpace(prepared.SpokenText))
            return null;

        var playbackRequest = _playback.CreateRequest(state, prepared.SpokenText);
        if (!interactive)
            return await _playback.PlayAsync(playbackRequest).ConfigureAwait(false);

        if (!_playback.TryStartBackground(playbackRequest))
        {
            _console.WriteLine("Ya hay una lectura en curso. Usa 'detener' o espera a que termine.");
        }
        return null;
    }

    /// <summary>Importa un documento y lo entrega al flujo de lectura.</summary>
    public async Task<PlaybackResult?> ReadFileAsync(string path, CliState state, bool interactive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(state);

        if (!Path.IsPathRooted(path))
            path = Path.GetFullPath(path);

        var document = await _documents.ImportAsync(path).ConfigureAwait(false);
        _console.WriteLine($"Documento: {document.Title} | formato: {document.Format} | " +
                          $"{(document.IsCode ? "código" : "texto")} | {document.Content.Length} caracteres");
        return await ReadTextAsync(document.Content, state, interactive, document.Title, document.IsCode)
            .ConfigureAwait(false);
    }
}
