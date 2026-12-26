using System.Text;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

public static partial class ExpressionNarrator
{
    /// <summary>Lectura hablada de un token de cadena, sin las comillas tipográficas.</summary>
    private static class StringNarration
    {
        // Tope de anidación de interpolaciones para que la recursión no desborde la pila.
        private const int MaxInterpolationDepth = 32;

        /// <summary>Un token de regex JS llega como String ('/ab+c/gi').</summary>
        internal static bool IsRegexLiteral(string text) =>
            text.Length >= 2 && text[0] == '/' && text.LastIndexOf('/') > 0;

        internal static string RegexNarration(string text, ProcessingCulture culture)
        {
            var lastSlash = text.LastIndexOf('/');
            var pattern = text[1..lastSlash];
            var flags = text[(lastSlash + 1)..];
            var label = culture == ProcessingCulture.Spanish ? "expresión regular " : "regular expression ";
            // Sin banderas pegadas al patrón ('ab/gi' se oía como una palabra).
            return flags.Length == 0 ? label + pattern : $"{label}{pattern} con banderas {flags}";
        }

        internal static string Read(string text, NarrationPolicy policy, ProcessingCulture culture,
            int nestingDepth = 0)
        {
            if (!policy.ReadStrings)
                return culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string";

            var i = 0;
            while (i < text.Length && CodeVocabulary.StringPrefixCharacters.Contains(text[i])) i++;
            if (i >= text.Length) return text;

            var prefix = text[..i];
            var raw = prefix.Contains('r') || prefix.Contains('R') || prefix.Contains('@');
            var quote = text[i];
            // Run de comillas: 1 normal, 3 triple/text-block, 3+ en cadenas raw de C#.
            var quoteLength = 1;
            if (i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote)
            {
                quoteLength = 3;
                while (i + quoteLength < text.Length && text[i + quoteLength] == quote) quoteLength++;
                // JS: dos comillas seguidas sin tercera al inicio no forman run;
                // '""' vacío es quoteLength 1 con cierre inmediato en end.
                if (quoteLength > 3 && text.Length < i + quoteLength * 2) quoteLength = 3;
            }
            var start = i + quoteLength;
            var end = text.Length;
            if (end >= start + quoteLength &&
                text.EndsWith(new string(quote, quoteLength), StringComparison.Ordinal))
                end -= quoteLength;
            if (start > end) return string.Empty;

            var content = text[start..end];
            var result = raw ? content : Unescape(content);
            if (prefix.Contains('@'))
            {
                // Verbatim de C#: la comilla doblada es una comilla literal.
                result = result.Replace(new string(quote, 2), quote.ToString());
            }
            else if (quote == '\'')
            {
                // SQL (y verbatim de otros lenguajes): '' dentro de un literal con
                // comilla simple es una comilla literal ('O''Brien' -> O'Brien).
                result = result.Replace("''", "'");
            }

            var interpolated = prefix.Contains('$') || prefix.Contains('f') || prefix.Contains('F') || quote == '`';
            return interpolated ? ExpandHoles(result, quote, policy, culture, nestingDepth) : result;
        }

        /// <summary>
        /// Narra los agujeros de una cadena interpolada como la expresión que son
        /// ('Hola {nombre}' / plantillas `Hola ${nombre}`), en vez de dejar las
        /// llaves para que el TTS las lea o las trague. '{{' es llave literal.
        /// </summary>
        private static string ExpandHoles(string content, char quote, NarrationPolicy policy,
            ProcessingCulture culture, int nestingDepth)
        {
            // Tope de anidación: una plantilla dentro de otra dentro de otra… no
            // puede desbordar la pila. Al alcanzarlo se conserva el contenido tal cual.
            if (nestingDepth >= MaxInterpolationDepth)
                return content;

            var sb = new StringBuilder(content.Length);
            var i = 0;
            while (i < content.Length)
            {
                var holeStart = -1;
                var holeLength = 0;
                if (quote == '`')
                {
                    if (content[i] == '$' && i + 1 < content.Length && content[i + 1] == '{')
                    {
                        holeStart = i;
                        holeLength = 2;
                    }
                }
                else if (content[i] == '{')
                {
                    if (i + 1 < content.Length && content[i + 1] == '{')
                    {
                        sb.Append('{');
                        i += 2;
                        continue;
                    }
                    holeStart = i;
                    holeLength = 1;
                }

                if (holeStart < 0)
                {
                    sb.Append(content[i]);
                    i++;
                    continue;
                }

                var depth = 1;
                var j = holeStart + holeLength;
                var holeBegin = j;
                while (j < content.Length && depth > 0)
                {
                    var c = content[j];
                    if (c == '"' || c == '\'' || c == '`')
                    {
                        // Cadena anidada dentro del agujero: saltarla entera.
                        j++;
                        while (j < content.Length && content[j] != c)
                        {
                            if (content[j] == '\\' && j + 1 < content.Length) j++;
                            j++;
                        }
                        if (j < content.Length) j++;
                        continue;
                    }
                    if (c == '{') depth++;
                    else if (c == '}' && --depth == 0) break;
                    j++;
                }

                var holeText = content[holeBegin..j];
                var narrated = ExpressionNarrator.NarrateTokens(SourceLexer.Tokenize(holeText, "generic"), culture, policy,
                    nestingDepth + 1);
                if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && narrated.Length > 0 &&
                    !char.IsWhiteSpace(narrated[0]))
                    sb.Append(' ');
                sb.Append(narrated);
                i = j < content.Length ? j + 1 : j;
            }
            return TextNormalization.CollapseWhitespace(sb.ToString());
        }

        /// <summary>
        /// Decodifica las secuencias de escape habituales para que el motor de voz no
        /// pronuncie 'barra n'. Los escapes desconocidos conservan solo el carácter.
        /// </summary>
        private static string Unescape(string value)
        {
            if (value.IndexOf('\\') < 0) return value;

            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\' || i + 1 >= value.Length)
                {
                    sb.Append(value[i]);
                    continue;
                }

                var escape = value[++i];

                // Forma JS '\u{1F600}': punto de código entre llaves.
                if (escape == 'u' && i + 1 < value.Length && value[i + 1] == '{')
                {
                    var close = value.IndexOf('}', i + 2);
                    if (close > i + 2 &&
                        int.TryParse(value.AsSpan(i + 2, close - (i + 2)),
                            System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var point) &&
                        point is >= 0 and <= 0x10FFFF && (point < 0xD800 || point > 0xDFFF))
                    {
                        sb.Append(char.ConvertFromUtf32(point));
                        i = close;
                        continue;
                    }
                }

                switch (escape)
                {
                    case 'n':
                    case 'r':
                    case 't':
                    case 'b':
                    case 'f':
                    case 'v':
                    case 'a':
                    case 'e':
                    case '0':
                        sb.Append(' ');
                        break;
                    case '\\':
                    case '"':
                    case '\'':
                    case '/':
                        sb.Append(escape);
                        break;
                    case 'u' when i + 4 < value.Length &&
                                  int.TryParse(value.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber,
                                      System.Globalization.CultureInfo.InvariantCulture, out var unicode):
                        sb.Append((char)unicode);
                        i += 4;
                        break;
                    case 'U' when i + 8 < value.Length &&
                                  int.TryParse(value.AsSpan(i + 1, 8), System.Globalization.NumberStyles.HexNumber,
                                      System.Globalization.CultureInfo.InvariantCulture, out var bigPoint) &&
                                      bigPoint is >= 0 and <= 0x10FFFF && (bigPoint < 0xD800 || bigPoint > 0xDFFF):
                        sb.Append(char.ConvertFromUtf32(bigPoint));
                        i += 8;
                        break;
                    case 'x' when i + 2 < value.Length &&
                                  int.TryParse(value.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber,
                                      System.Globalization.CultureInfo.InvariantCulture, out var ascii):
                        sb.Append((char)ascii);
                        i += 2;
                        break;
                    default:
                        sb.Append(escape);
                        break;
                }
            }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------
    // Pronunciación de identificadores
    // ------------------------------------------------------------------
}
