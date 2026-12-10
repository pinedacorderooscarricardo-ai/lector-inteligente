using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Reading;

/// <summary>
/// Preferencias de lectura ya separadas de la UI. Sus campos son los valores que
/// el ViewModel expone como cadenas; la conversión a enums vive en la fábrica.
/// </summary>
public sealed record ReadingPreferences(
    bool CodeModeEnabled,
    string CodeReadingMode,
    string ReadingCulture,
    bool SymbolsEnabled,
    string SymbolMode,
    string EmojiMode,
    string NumberMode,
    double ReadingRate,
    string? SourceFileName = null,
    string? ProgrammingLanguage = null,
    double ReadingVolume = 1.0,
    double ReadingPitch = 1.0);

/// <summary>
/// Traduce preferencias de la interfaz a una <see cref="ReadingRequest"/>. Antes
/// este mapeo estaba dentro del ViewModel de MAUI, sin poder probarse.
/// </summary>
public static class ReadingRequestFactory
{
    public static ReadingRequest Create(string text, ReadingPreferences preferences, string? voiceId)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(preferences);

        var kind = preferences.CodeModeEnabled ? ReadingInputKind.Code : ReadingInputKind.PlainText;
        // Las preferencias siguen siendo cadenas porque las expone la UI; aquí se
        // aceptan tanto los nombres del enum como las etiquetas localizadas, y
        // cualquier valor desconocido cae en el valor por defecto de siempre.
        var mode = Parse(preferences.CodeReadingMode, CodeReadingMode.Natural,
            ("Explicación", CodeReadingMode.Explanation),
            ("Explanation", CodeReadingMode.Explanation),
            ("Técnico", CodeReadingMode.TechnicalFallback),
            ("Technical", CodeReadingMode.TechnicalFallback));

        var culture = Parse(preferences.ReadingCulture, ProcessingCulture.Spanish,
            ("English", ProcessingCulture.English),
            ("Español", ProcessingCulture.Spanish));
        var symbolMode = preferences.SymbolsEnabled
            ? Parse(preferences.SymbolMode, Lector.Shared.Enums.SymbolMode.Interpret)
            : Lector.Shared.Enums.SymbolMode.Verbatim;

        var textOptions = new TextProcessingOptions
        {
            SymbolMode = symbolMode,
            EmojiMode = Parse(preferences.EmojiMode, EmojiMode.Interpret),
            NumberMode = Parse(preferences.NumberMode, NumberMode.Contextual),
            Culture = culture
        };

        // El nombre del archivo importado es evidencia de detección (la
        // extensión) y el lenguaje forzado, si el usuario lo eligió, manda
        // sobre la detección automática.
        return new ReadingRequest(text, kind, mode,
            TextOptions: textOptions,
            CodeOptions: new CodeReadingOptions
            {
                Mode = mode,
                Culture = culture,
                // El mismo SymbolMode resuelto (incluido Verbatim con el
                // interruptor desactivado): si no, el motor de código perdería
                // el interruptor fuera de la ruta del coordinador.
                SymbolMode = symbolMode,
                FileName = preferences.SourceFileName,
                Language = preferences.ProgrammingLanguage
            },
            Playback: new PlaybackRequest(string.Empty,
                VoiceId: voiceId,
                Rate: preferences.ReadingRate,
                Volume: preferences.ReadingVolume,
                Pitch: preferences.ReadingPitch,
                Culture: culture == ProcessingCulture.Spanish ? "es-ES" : "en-US"));
    }

    private static T Parse<T>(string value, T fallback, params (string Label, T Value)[] aliases)
        where T : struct, Enum
    {
        if (value is not null)
        {
            foreach (var (label, mapped) in aliases)
            {
                if (string.Equals(value, label, StringComparison.OrdinalIgnoreCase))
                    return mapped;
            }
        }

        return Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
    }
}
