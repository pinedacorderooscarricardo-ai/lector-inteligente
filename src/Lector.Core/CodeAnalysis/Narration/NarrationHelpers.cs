using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis.Narration;

/// <summary>
/// Ayudantes de redacción compartidos por los narradores extraídos: pronunciación
/// de identificadores, sufijos de tipo y formato de parámetros y argumentos.
/// </summary>
internal static class NarrationHelpers
{
    internal static string Pronounce(string? value, CodeReadingOptions options)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return options.IdentifierStyle == IdentifierPronunciation.Natural
            ? ExpressionNarrator.PronounceIdentifier(value, options.Culture)
            : value;
    }

    /// <summary>Sufijo « con argumentos …»/« with arguments …» de decoradores y atributos.</summary>
    internal static string WithArguments(string value, bool spanish) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : spanish ? " con argumentos " + value : " with arguments " + value;

    /// <summary>Sufijo « de tipo …»/« of type …», vacío si el tipo ya venido vacío.</summary>
    internal static string TypeSuffix(string type, bool spanish) =>
        string.IsNullOrEmpty(type)
            ? string.Empty
            : spanish ? $" de tipo {type}" : $" of type {type}";

    internal static string FormatParameters(IReadOnlyList<string>? parameters, bool spanish,
        CodeReadingOptions? options = null)
    {
        if (parameters is null || parameters.Count == 0) return string.Empty;
        // El estilo de identificador del usuario también rige aquí (antes se
        // pronunciaban siempre separados, incluso con el estilo Verbatim).
        var spoken = parameters.Select(p =>
        {
            // Entrada «nombre=valor» (valor por defecto del parser): se anuncia
            // el nombre pronunciado y después el valor, en el idioma de lectura.
            var equals = p.IndexOf('=');
            if (equals > 0)
            {
                var name = p[..equals];
                var defaultValue = p[(equals + 1)..];
                var spokenName = options?.IdentifierStyle == IdentifierPronunciation.Verbatim
                    ? name
                    : ExpressionNarrator.PronounceIdentifier(name,
                        spanish ? ProcessingCulture.Spanish : ProcessingCulture.English);
                return spanish
                    ? $"{spokenName} con valor por defecto {defaultValue}"
                    : $"{spokenName} defaulting to {defaultValue}";
            }
            return options?.IdentifierStyle == IdentifierPronunciation.Verbatim
                ? p
                : ExpressionNarrator.PronounceIdentifier(p,
                    spanish ? ProcessingCulture.Spanish : ProcessingCulture.English);
        }).ToArray();
        if (spanish)
            return spoken.Length == 1
                ? $" con parámetro {spoken[0]}"
                : $" con parámetros {string.Join(", ", spoken[..^1])} y {spoken[^1]}";
        return spoken.Length == 1
            ? $" with parameter {spoken[0]}"
            : $" with parameters {string.Join(", ", spoken[..^1])} and {spoken[^1]}";
    }

    internal static bool HasReturnType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return false;
        var lower = type.ToLowerInvariant().TrimEnd('*').Trim();
        return !CodeVocabulary.VoidTypeWords.Contains(lower);
    }

    internal static string AccessorText(string? accessors, bool spanish)
    {
        if (string.IsNullOrWhiteSpace(accessors)) return string.Empty;
        var set = accessors.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (!spanish)
        {
            var partsEn = new List<string>();
            if (set.Contains("get")) partsEn.Add("read");
            if (set.Contains("set")) partsEn.Add("write");
            if (set.Contains("init")) partsEn.Add("initialization");
            if (set.Contains("add")) partsEn.Add("add");
            if (set.Contains("remove")) partsEn.Add("remove");
            return string.Join(" and ", partsEn);
        }

        if (set.Contains("get") && (set.Contains("set") || set.Contains("init")))
            return "lectura y escritura";
        if (set.Contains("get")) return "lectura";
        if (set.Contains("set") || set.Contains("init")) return "escritura";
        if (set.Contains("add") || set.Contains("remove")) return "suscripción";
        return string.Empty;
    }
}
