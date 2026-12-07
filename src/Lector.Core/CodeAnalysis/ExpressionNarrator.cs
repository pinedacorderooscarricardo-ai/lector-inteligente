using System.Text;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>Política de narración derivada de las opciones del usuario.</summary>
internal sealed record NarrationPolicy(
    bool ReadStrings = true,
    SymbolMode SymbolMode = SymbolMode.Interpret,
    IReadOnlySet<string>? SymbolExceptions = null,
    IdentifierPronunciation IdentifierStyle = IdentifierPronunciation.Natural)
{
    /// <summary>Única fábrica: evita que cada narrador reconstruya la política a mano.</summary>
    public static NarrationPolicy FromOptions(CodeReadingOptions options) =>
        new(options.ReadStrings, options.SymbolMode, options.SymbolExceptions,
            options.IdentifierStyle);

    /// <summary>Política histórica para expresiones sin opciones del usuario.</summary>
    public static NarrationPolicy Default { get; } = new();
}

/// <summary>
/// Convierte operadores, símbolos e identificadores en palabras habladas. Trabaja sobre
/// tokens, de modo que un operador dentro de una cadena o comentario nunca se pronuncia
/// como operador. Nunca ejecuta código.
/// </summary>
public static class ExpressionNarrator
{
    private static readonly (string Op, string Es, string En)[] Operators =
    {
        // Compuestos primero: el reconocimiento por prefijo no debe descomponerlos.
        (">>>=", " desplazado a la derecha y asignado en ", " right-shift assigned to "),
        ("<<=", " desplazado a la izquierda y asignado en ", " left-shift assigned to "),
        (">>=", " desplazado a la derecha y asignado en ", " right-shift assigned to "),
        ("??=", " asignado por valor por defecto a ", " null-coalescing assigned to "),
        ("**=", " elevado a la potencia y asignado en ", " exponent assigned to "),
        ("!==", " estrictamente distinto de ", " strictly not equal to "),
        ("===", " estrictamente igual a ", " strictly equal to "),
        ("&&=", " y acumulado en ", " and assigned "),
        ("||=", " o acumulado en ", " or assigned "),
        ("&&", " y ", " and "), ("||", " o ", " or "),
        ("==", " igual a ", " equals "), ("!=", " distinto de ", " not equal to "),
        (">=", " mayor o igual que ", " greater than or equal to "),
        ("<=", " menor o igual que ", " less than or equal to "),
        ("<<", " desplazado a la izquierda ", " shifted left "),
        (">>", " desplazado a la derecha ", " shifted right "),
        ("++", " incrementado en uno ", " incremented by one "),
        ("--", " decrementado en uno ", " decremented by one "),
        ("+=", " incrementado en ", " increased by "), ("-=", " decrementado en ", " decreased by "),
        ("*=", " multiplicado y asignado en ", " multiplied and assigned to "),
        ("/=", " dividido y asignado en ", " divided and assigned to "),
        ("%=", " módulo y asignado en ", " modulo and assigned to "),
        ("&=", " y bit a bit asignado en ", " bitwise and assigned to "),
        ("|=", " o bit a bit asignado en ", " bitwise or assigned to "),
        ("^=", " xor bit a bit asignado en ", " bitwise xor assigned to "),
        ("**", " elevado a la potencia de ", " to the power of "),
        ("??", " valor por defecto ", " null coalescing "),
        ("?.", " acceso seguro a ", " safe access to "),
        ("=>", " devuelve ", " returns "),
        ("->", " apunta a ", " points to "),
        ("::", " ámbito de ", " scope of "),
        (":=", " asignado como ", " assigned as "),
        ("...", " etcétera ", " and so on "),
        ("+", " más ", " plus "), ("-", " menos ", " minus "),
        ("*", " multiplicado por ", " times "), ("/", " dividido entre ", " divided by "),
        ("%", " módulo ", " modulo "), (">", " mayor que ", " greater than "),
        ("<", " menor que ", " less than "), ("=", " igual a ", " equals "),
        ("!", " no ", " not "), ("~", " complemento de ", " bitwise not of "),
        ("?", " o alternativamente ", " or alternatively "),
        ("&", " y bit a bit ", " bitwise and "), ("|", " o bit a bit ", " bitwise or "),
        ("^", " xor bit a bit ", " bitwise xor ")
    };

    private static readonly Dictionary<string, (string Es, string En)> KeywordWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["and"] = (" y ", " and "), ["or"] = (" o ", " or "), ["not"] = (" no ", " not "),
        ["in"] = (" en ", " in "), ["is"] = (" es ", " is "),
        ["true"] = ("verdadero", "true"), ["false"] = ("falso", "false"),
        ["null"] = ("nulo", "null"), ["None"] = ("nulo", "none"),
        ["undefined"] = ("sin definir", "undefined")
    };

    /// <summary>Narra una expresión en texto plano (API histórica, ahora basada en tokens).</summary>
    public static string Narrate(string expression, ProcessingCulture culture)
    {
        if (string.IsNullOrWhiteSpace(expression)) return string.Empty;
        var tokens = SourceLexer.Tokenize(expression, "generic");
        return TextNormalization.CollapseWhitespace(NarrateTokens(tokens, culture, NarrationPolicy.Default));
    }

    /// <summary>Palabra hablada de un operador, o el símbolo original si no se conoce.</summary>
    public static string OperatorWord(string op, ProcessingCulture culture)
    {
        foreach (var (pattern, es, en) in Operators)
        {
            if (string.Equals(pattern, op, StringComparison.Ordinal))
                return culture == ProcessingCulture.Spanish ? es.Trim() : en.Trim();
        }
        return op;
    }

    /// <summary>Narra una secuencia de tokens ya lexada.</summary>
    internal static string NarrateTokens(IReadOnlyList<CodeToken> tokens, ProcessingCulture culture,
        NarrationPolicy policy)
    {
        var sb = new StringBuilder(tokens.Count * 8);

        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case CodeTokenKind.NewLine:
                    Append(sb, " ");
                    break;

                case CodeTokenKind.Comment:
                    // Los comentarios se narran como instrucciones independientes.
                    break;

                case CodeTokenKind.String:
                    Append(sb, policy.ReadStrings
                        ? (policy.SymbolMode == SymbolMode.Verbatim
                            ? token.Text
                            : ReadString(token.Text, policy, culture))
                        : (culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string"));
                    break;

                case CodeTokenKind.Identifier:
                    Append(sb, policy.IdentifierStyle == IdentifierPronunciation.Natural
                        ? PronounceIdentifier(token.Text, culture)
                        : token.Text);
                    break;

                case CodeTokenKind.Keyword:
                    Append(sb, KeywordWords.TryGetValue(token.Text, out var pair)
                        ? (culture == ProcessingCulture.Spanish ? pair.Es : pair.En)
                        : token.Text);
                    break;

                case CodeTokenKind.Number:
                case CodeTokenKind.Other:
                    Append(sb, token.Text);
                    break;

                case CodeTokenKind.Operator:
                    Append(sb, NarrateOperator(token.Text, culture, policy));
                    break;

                case CodeTokenKind.Delimiter:
                    Append(sb, NarrateDelimiter(token.Text, culture, policy));
                    break;
            }
        }

        return TextNormalization.CollapseWhitespace(sb.ToString());
    }

    /// <summary>
    /// Narra una parte ya separada por el parser (por ejemplo, las tres expresiones de un
    /// bucle) reutilizando exactamente la política del llamador. Si no hay tokens se
    /// tokeniza el texto con el perfil del lenguaje para no perder cadenas ni operadores.
    /// </summary>
    internal static string NarratePart(IReadOnlyList<CodeToken>? tokens, string? text, string? language,
        ProcessingCulture culture, NarrationPolicy policy)
    {
        var source = tokens ?? (string.IsNullOrWhiteSpace(text)
            ? Array.Empty<CodeToken>()
            : SourceLexer.Tokenize(text, language));
        return NarrateTokens(source, culture, policy);
    }

    /// <summary>
    /// Pronuncia un identificador respetando mayúsculas, acrónimos y números, sin
    /// cambiar su significado. Los nombres muy largos se conservan para no generar
    /// una lectura interminable.
    /// </summary>
    internal static string PronounceIdentifier(string identifier, ProcessingCulture culture)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return identifier;
        if (identifier.Length > 64) return identifier;

        var result = new StringBuilder(identifier.Length + 8);
        foreach (var rawPart in SplitOnSeparators(identifier))
        {
            if (result.Length > 0) result.Append(' ');
            result.Append(SplitCamelCase(rawPart));
        }
        return TextNormalization.CollapseWhitespace(result.ToString());
    }

    private static IEnumerable<string> SplitOnSeparators(string value)
    {
        var start = -1;
        for (var i = 0; i <= value.Length; i++)
        {
            var valid = i < value.Length && (char.IsLetterOrDigit(value[i]));
            if (valid && start < 0) start = i;
            if (!valid && start >= 0)
            {
                yield return value[start..i];
                start = -1;
            }
        }
    }

    private static string SplitCamelCase(string part)
    {
        if (part.Length <= 2) return part;
        var sb = new StringBuilder(part.Length + 8);
        sb.Append(part[0]);

        for (var i = 1; i < part.Length; i++)
        {
            var current = part[i];
            var previous = part[i - 1];
            var next = i + 1 < part.Length ? part[i + 1] : '\0';

            var digitChange = char.IsDigit(previous) != char.IsDigit(current);
            var lowerToUpper = char.IsLower(previous) && char.IsUpper(current);
            // HTTPResponse -> HTTP Response: se corta antes de la última mayúscula
            // de un acrónimo cuando detrás viene una palabra con inicial mayúscula.
            var acronymBoundary = char.IsUpper(previous) && char.IsUpper(current) && char.IsLower(next);

            if (digitChange || lowerToUpper || acronymBoundary)
                sb.Append(' ');
            // 'nombreUsuario' se pronuncia 'nombre usuario'; 'HTTPResponse' conserva
            // la mayúscula porque el límite pertenece a un acrónimo.
            sb.Append(lowerToUpper ? char.ToLowerInvariant(current) : current);
        }
        return sb.ToString();
    }

    private static string ReadString(string text, NarrationPolicy policy, ProcessingCulture culture)
    {
        if (!policy.ReadStrings)
            return culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string";

        var i = 0;
        while (i < text.Length && StringPrefixCharacters.IndexOf(text[i]) >= 0) i++;
        if (i >= text.Length) return text;

        var quote = text[i];
        var quoteLength = i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote ? 3 : 1;
        var start = i + quoteLength;
        var end = text.Length;
        if (end >= start + quoteLength &&
            text.EndsWith(new string(quote, quoteLength), StringComparison.Ordinal))
            end -= quoteLength;
        return start <= end ? text[start..end] : string.Empty;
    }

    private const string StringPrefixCharacters = "rRbBuUfF$@";

    private static string NarrateOperator(string op, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolExceptions?.Contains(op) == true)
            return SymbolCatalog.TryGet(op[0], out var definition)
                ? definition.Literal(culture)
                : op;

        if (policy.SymbolMode == SymbolMode.Verbatim)
            return op;

        // En modo Omit los operadores se pronuncian: eliminarlos cambiaría el significado.
        return OperatorWord(op, culture);
    }

    private static string NarrateDelimiter(string symbol, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolMode == SymbolMode.Verbatim || policy.SymbolExceptions?.Contains(symbol) == true)
            return SymbolCatalog.TryGet(symbol[0], out var definition)
                ? definition.Literal(culture)
                : symbol;

        // Paréntesis, llaves, corchetes, comas y puntos y coma estructurales no se leen.
        return string.Empty;
    }

    private static void Append(StringBuilder sb, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && !char.IsWhiteSpace(text[0]))
            sb.Append(' ');
        sb.Append(text);
    }

}
