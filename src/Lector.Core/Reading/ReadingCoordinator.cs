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
        var isCode = request.Kind == ReadingInputKind.Code ||
                     (request.Kind == ReadingInputKind.Auto && LanguageDetector.Detect(request.Content) != "text");

        if (isCode)
        {
            var codeOptions = request.CodeOptions ?? new CodeReadingOptions();
            codeOptions.Mode = request.CodeMode;
            var result = _codeEngine.Read(request.Content, codeOptions);
            var processed = _textProcessor.Process(result.Narration, request.TextOptions);
            var notes = result.Notes.Concat(processed.Notes).ToArray();
            return new PreparedReading(processed.SpokenText, result.DetectedLanguage, notes, true, request.Playback);
        }

        var plain = _textProcessor.Process(request.Content, request.TextOptions);
        return new PreparedReading(plain.SpokenText, "text", plain.Notes, false, request.Playback);
    }

    public Task PlayAsync(PreparedReading reading, CancellationToken ct = default)
    {
        var playback = reading.PlaybackRequest ?? new PlaybackRequest(reading.SpokenText);
        return _playback.PlayAsync(playback with { SpokenText = reading.SpokenText }, ct);
    }

    public Task PlayAsync(ReadingRequest request, CancellationToken ct = default)
    {
        var prepared = Prepare(request);
        var playback = request.Playback ?? new PlaybackRequest(prepared.SpokenText);
        return _playback.PlayAsync(playback with { SpokenText = prepared.SpokenText }, ct);
    }
}
