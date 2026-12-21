using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Reading;

/// <summary>Tipo de contenido de entrada.</summary>
public enum ReadingInputKind { Auto, PlainText, Code }

/// <summary>Solicitud de lectura de alto nivel.</summary>
public sealed record ReadingRequest(
    string Content,
    ReadingInputKind Kind = ReadingInputKind.Auto,
    CodeReadingMode CodeMode = CodeReadingMode.Natural,
    TextProcessingOptions? TextOptions = null,
    CodeReadingOptions? CodeOptions = null,
    PlaybackRequest? Playback = null);

/// <summary>Texto listo para reproducir, con trazabilidad del proceso.</summary>
public sealed record PreparedReading(
    string SpokenText,
    string DetectedLanguage,
    IReadOnlyList<ProcessingNote> Notes,
    bool WasCode,
    PlaybackRequest? PlaybackRequest = null);

/// <summary>
/// Orquesta el procesamiento lingüístico y la interpretación de código. Tanto el texto
/// como el código terminan en el mismo <see cref="ISpeechPlaybackEngine"/>.
/// </summary>
public sealed class ReadingCoordinator
{
    private readonly ITextProcessor _textProcessor;
    private readonly ICodeReadingEngine _codeEngine;
    private readonly ISpeechPlaybackEngine _playback;

    public ReadingCoordinator(ITextProcessor textProcessor, ICodeReadingEngine codeEngine,
        ISpeechPlaybackEngine playback)
    {
        _textProcessor = textProcessor ?? throw new ArgumentNullException(nameof(textProcessor));
        _codeEngine = codeEngine ?? throw new ArgumentNullException(nameof(codeEngine));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
    }

    public PreparedReading Prepare(ReadingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var detection = LanguageDetector.DetectDetailed(request.Content, request.CodeOptions?.FileName);
        // En modo automático solo se interpreta como código si la evidencia supera el
        // umbral: la prosa que menciona palabras clave no debe cambiar de modalidad.
        // Un lenguaje de programación forzado explícitamente sí es decisión del
        // usuario: entra en código sin necesidad de --codigo adicional.
        var forcedLanguage = !string.IsNullOrWhiteSpace(request.CodeOptions?.Language);
        var isCode = request.Kind == ReadingInputKind.Code ||
                     (request.Kind == ReadingInputKind.Auto &&
                      (forcedLanguage || detection.IsCodeLike ||
                       LanguageDetector.LooksLikeCode(request.Content)));

        if (isCode)
        {
            // Las opciones son registros inmutables: cada ajuste produce una copia y
            // las opciones del llamador nunca se modifican.
            var codeOptions = (request.CodeOptions ?? new CodeReadingOptions()) with
            {
                Mode = request.CodeMode
            };
            if (request.TextOptions is not null)
            {
                codeOptions = codeOptions with
                {
                    Culture = request.TextOptions.Culture,
                    SymbolMode = request.TextOptions.SymbolMode,
                    SymbolExceptions = new HashSet<string>(request.TextOptions.SymbolExceptions,
                        StringComparer.Ordinal)
                };
            }
            var result = _codeEngine.Read(request.Content, codeOptions);
            // El texto narrado debe usar la misma cultura y símbolos que la narración,
            // aunque el llamador no haya construido opciones de texto.
            var textOptions = request.TextOptions ?? new TextProcessingOptions
            {
                Culture = codeOptions.Culture,
                SymbolMode = codeOptions.SymbolMode,
                SymbolExceptions = codeOptions.SymbolExceptions
            };
            // La narración ya aplicó el modo de símbolos en la primera pasada:
            // la segunda solo normaliza números/emojis y conserva los símbolos
            // tal cual. Reinterpretarlos aquí corrompería el contenido ya
            // resuelto (p. ej. el '+' de una cadena "http://x/a+b" se leería
            // como «más» en vez de conservarse).
            // Las excepciones de símbolos tampoco se reaplican aquí: en segunda
            // pasada el contenido de una cadena ya llega sin comillas, y una
            // excepción «+» reinterpretaría el «+» de un literal ("a+b").
            var narrationOptions = textOptions with
            {
                SymbolMode = SymbolMode.Verbatim,
                SymbolExceptions = new HashSet<string>(StringComparer.Ordinal)
            };
            var processed = _textProcessor.Process(result.Narration, narrationOptions);
            var notes = result.Notes.Concat(processed.Notes).ToArray();
            return new PreparedReading(processed.SpokenText, result.DetectedLanguage, notes, true, request.Playback);
        }

        var plain = _textProcessor.Process(request.Content, request.TextOptions);
        return new PreparedReading(plain.SpokenText, "text", plain.Notes, false, request.Playback);
    }

    /// <summary>Preparación fuera del hilo de interfaz para documentos extensos.</summary>
    public async Task<PreparedReading> PrepareAsync(ReadingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // La ruta corta es síncrona: sin esta comprobación bloqueaba al llamador
        // aunque el token ya estuviera cancelado.
        ct.ThrowIfCancellationRequested();
        if (request.Content.Length < 16_000)
            return Prepare(request);
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return Prepare(request);
        }, ct).ConfigureAwait(false);
    }

    public Task PlayAsync(PreparedReading reading, CancellationToken ct = default)
    {
        var playback = reading.PlaybackRequest ?? new PlaybackRequest(reading.SpokenText);
        return _playback.PlayAsync(playback with { SpokenText = reading.SpokenText }, ct);
    }

    public async Task PlayAsync(ReadingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prepared = await PrepareAsync(request, ct).ConfigureAwait(false);
        var playback = request.Playback ?? new PlaybackRequest(prepared.SpokenText);
        await _playback.PlayAsync(playback with { SpokenText = prepared.SpokenText }, ct).ConfigureAwait(false);
    }
}
