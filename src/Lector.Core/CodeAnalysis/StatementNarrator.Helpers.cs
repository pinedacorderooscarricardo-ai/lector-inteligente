using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

internal static partial class StatementNarrator
{
    private static string SymbolWord(ParsedStatement statement, CodeReadingOptions options)
    {
        var op = statement.Operator ?? "=";
        if (options.SymbolExceptions.Contains(op) ||
            options.SymbolMode == SymbolMode.Literal)
        {
            // «signo de más», «igual»…: el nombre del símbolo, no su lectura
            // interpretada. Las excepciones del usuario mandan también aquí.
            return ExpressionNarrator.LiteralOperatorWord(op, options.Culture);
        }
        if (options.SymbolMode == SymbolMode.Verbatim)
            return op;
        return ExpressionNarrator.OperatorWord(op, options.Culture);
    }

    private static string Pronounce(string? value, CodeReadingOptions options)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return options.IdentifierStyle == IdentifierPronunciation.Natural
            ? ExpressionNarrator.PronounceIdentifier(value, options.Culture)
            : value;
    }

    /// <summary>Sufijo « con …»/« with …» para el valor narrado, vacío si no hay valor.</summary>
    private static string WithValue(string value, bool spanish) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : spanish ? " con " + value : " with " + value;

    /// <summary>Sufijo « con argumentos …»/« with arguments …» de decoradores y atributos.</summary>
    private static string WithArguments(string value, bool spanish) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : spanish ? " con argumentos " + value : " with arguments " + value;

    /// <summary>Sufijo « de tipo …»/« of type …», vacío si el tipo ya venido vacío.</summary>
    private static string TypeSuffix(string type, bool spanish) =>
        string.IsNullOrEmpty(type)
            ? string.Empty
            : spanish ? $" de tipo {type}" : $" of type {type}";

    private static string FormatParameters(IReadOnlyList<string>? parameters, bool spanish,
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

    private static bool HasReturnType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return false;
        var lower = type.ToLowerInvariant().TrimEnd('*').Trim();
        return !CodeVocabulary.VoidTypeWords.Contains(lower);
    }

    private static string AccessorText(string? accessors, bool spanish)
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

    // Tope de anidamiento de genéricos/arrays: sin él, un tipo patológico
    // «A<A<A<…» desbordaba la pila (incapturable), a diferencia de las
    // interpolaciones, que ya están capadas. Al alcanzarlo se degrada a
    // «tipo»/«type» conservando el resto de la narración.
    private const int MaxTypeNestingDepth = 32;

    private static string TypeName(string? type, bool spanish, bool naturalStyle = true, int depth = 0)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        if (depth >= MaxTypeNestingDepth) return spanish ? "tipo" : "type";
        var trimmed = type.Trim();
        // El puntero («int*») se anuncia («entero puntero»): no se recorta en
        // silencio como si fuera el tipo base.
        var pointerSuffix = trimmed.EndsWith('*') ? (spanish ? " puntero" : " pointer") : string.Empty;
        if (pointerSuffix.Length > 0)
            trimmed = trimmed.TrimEnd('*').Trim();
        var culture = spanish ? ProcessingCulture.Spanish : ProcessingCulture.English;
        string Spoken(string raw) => naturalStyle
            ? ExpressionNarrator.PronounceIdentifier(raw, culture)
            : raw;

        var generic = trimmed.IndexOf('<');
        if (generic > 0 && trimmed.EndsWith('>'))
        {
            var outer = trimmed[..generic];
            var inner = trimmed[(generic + 1)..^1];
            var innerName = TypeName(inner, spanish, naturalStyle, depth + 1);
            return (spanish ? $"{Spoken(outer)} de {innerName}" : $"{Spoken(outer)} of {innerName}") + pointerSuffix;
        }
        if (trimmed.EndsWith("[]", StringComparison.Ordinal))
            return (spanish ? $"arreglo de {TypeName(trimmed[..^2], true, naturalStyle, depth + 1)}"
                : $"array of {TypeName(trimmed[..^2], false, naturalStyle, depth + 1)}") + pointerSuffix;

        var lower = trimmed.ToLowerInvariant().TrimEnd('*');
        // Formas nominales (no adjetivos): se usan tras «de tipo» y tras
        // «devuelve», donde «entera» sonaba a adjetivo suelto («devuelve
        // entera») y «entero» nombra el tipo («devuelve un entero» se lee
        // bien en los dos contextos con la fórmula actual). La tabla de
        // formas nominales es única: CodeVocabulary.SpanishTypeWords.
        if (!spanish) return Spoken(trimmed.Replace("::", " ")) + pointerSuffix;
        var result = CodeVocabulary.SpanishTypeWords.TryGetValue(lower, out var spokenType)
            ? spokenType
            : Spoken(trimmed.Replace("::", " "));
        return result + pointerSuffix;
    }
}
