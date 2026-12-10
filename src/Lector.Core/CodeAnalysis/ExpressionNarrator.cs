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
    IdentifierPronunciation IdentifierStyle = IdentifierPronunciation.Natural,
    bool KeepListPunctuation = false)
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
    // Tope de anidación de interpolaciones para que la recursión no desborde la pila.
    private const int MaxInterpolationDepth = 32;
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
        ("<>", " distinto de ", " not equal to "), // SQL: desigualdad clásica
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
        ("??", " o, si no hay valor, ", " or, if none, "),
        ("?.", " acceso seguro a ", " safe access to "),
        (">>>", " desplazado a la derecha sin signo ", " unsigned right shift "),
        ("=>", " devuelve ", " returns "),
        ("->", " apunta a ", " points to "),
        ("::", " ", " "), // 'std::cout' se lee en orden: «std cout»
        (":=", " asignado como ", " assigned as "),
        ("...", " etcétera ", " and so on "),
        ("..", " rango hasta ", " range to "),
        ("\\", " barra invertida ", " backslash "),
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
        ["undefined"] = ("sin definir", "undefined"),
        ["new"] = ("nuevo", "new"),
        // Estructurales habituales en lectura de reserva: traducirlas deja la
        // frase en español coherente en vez de mezclar idiomas.
        ["as"] = (" como ", " as "), ["else"] = ("en caso contrario", "else"),
        ["if"] = ("si", "if"), ["elif"] = ("en caso contrario, si", "elif"),
        ["for"] = ("para", "for"), ["while"] = ("mientras", "while"),
        ["def"] = ("define", "defines"), ["class"] = ("clase", "class"),
        ["function"] = ("función", "function"), ["return"] = ("devuelve", "returns"),
        ["import"] = ("importa", "imports"),
        // Sin "from": en SQL (FROM) debe conservarse como palabra SQL leída
        // por el TTS; traducirla rompía la narración SQL existente.
        ["with"] = ("con", "with"), ["await"] = ("espera", "awaits"),
        ["throw"] = ("lanza", "throws"), ["raise"] = ("lanza", "raises"),
        ["try"] = ("intenta", "try"), ["catch"] = ("captura", "catches"),
        ["except"] = ("captura", "excepts"), ["finally"] = ("finalmente", "finally"),
        ["switch"] = ("selección según", "switch on"), ["case"] = ("caso", "case")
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
    /// <param name="nestingDepth">
    /// Profundidad de anidación de interpolaciones. Acota la recursión
    /// ExpandHoles → NarrateTokens → ReadString → ExpandHoles que, sin límite,
    /// desborda la pila con una entrada adversarial.
    /// </param>
    internal static string NarrateTokens(IReadOnlyList<CodeToken> tokens, ProcessingCulture culture,
        NarrationPolicy policy, int nestingDepth = 0)
    {
        var sb = new StringBuilder(tokens.Count * 8);

        // Operador ternario ?: cada '?' con un ':' al mismo nivel de anidación
        // se narra como condición («si es cierto,» / «si no,») en vez de leer
        // «o alternativamente» y tragar el ':' (que perdía la alternativa).
        var ternaryQuestions = new HashSet<int>();
        var ternaryColons = new HashSet<int>();
        for (var t = 0; t < tokens.Count; t++)
        {
            if (tokens[t].Text != "?")
                continue;
            var depth = 0;
            for (var j = t + 1; j < tokens.Count; j++)
            {
                var candidate = tokens[j];
                if (candidate.Text is "(" or "[" or "{")
                    depth++;
                else if (candidate.Text is ")" or "]" or "}")
                {
                    if (depth == 0)
                        break;
                    depth--;
                }
                else if (depth == 0 && candidate.Text == ";")
                {
                    break;
                }
                else if (depth == 0 && candidate.Text == ":")
                {
                    ternaryQuestions.Add(t);
                    ternaryColons.Add(j);
                    break;
                }
            }
        }

        // Genéricos en expresiones («new List<int> {…}», «Obtener<int>(5)»): el
        // segmento <…> se omite en modo interpretado para no oír «menor que».
        // La marca exige un '>' emparejado seguido de '(' o '{' (llamada o
        // constructor), que es donde el ángulo no puede ser una comparación.
        var genericAngles = new HashSet<int>();
        for (var t = 0; t < tokens.Count; t++)
        {
            if (tokens[t].Text != "<" || t == 0 ||
                tokens[t - 1].Kind is not (CodeTokenKind.Identifier or CodeTokenKind.Keyword))
                continue;
            var angleDepth = 0;
            for (var j = t; j < tokens.Count; j++)
            {
                if (tokens[j].Text == "<") angleDepth++;
                else if (tokens[j].Text == ">")
                {
                    angleDepth--;
                    if (angleDepth == 0)
                    {
                        if (j + 1 < tokens.Count && tokens[j + 1].Text is "(" or "{")
                        {
                            for (var k = t; k <= j; k++)
                                genericAngles.Add(k);
                        }
                        break;
                    }
                }
            }
        }

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (genericAngles.Contains(index) &&
                policy.SymbolMode is SymbolMode.Interpret or SymbolMode.Omit)
                continue;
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
                        ? (policy.SymbolMode is SymbolMode.Verbatim or SymbolMode.Literal
                            ? token.Text
                            : IsRegexLiteral(token.Text)
                                ? RegexNarration(token.Text, culture)
                                : ReadString(token.Text, policy, culture, nestingDepth))
                        : (culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string"));
                    break;

                case CodeTokenKind.Identifier:
                    Append(sb, policy.IdentifierStyle == IdentifierPronunciation.Natural
                        ? PronounceIdentifier(token.Text, culture)
                        : token.Text);
                    break;

                case CodeTokenKind.Keyword:
                    // En Verbatim (modo técnico) la palabra clave se lee tal
                    // cual: traducirla mezclaría la lectura técnica.
                    Append(sb, policy.SymbolMode == SymbolMode.Verbatim
                        ? token.Text
                        : KeywordWords.TryGetValue(token.Text, out var pair)
                            ? (culture == ProcessingCulture.Spanish ? pair.Es : pair.En)
                            : token.Text);
                    break;

                case CodeTokenKind.Number:
                case CodeTokenKind.Other:
                    Append(sb, token.Text);
                    break;

                case CodeTokenKind.Operator:
                    if (ternaryColons.Contains(index) && policy.SymbolMode != SymbolMode.Verbatim)
                    {
                        Append(sb, policy.SymbolMode == SymbolMode.Literal
                            ? (culture == ProcessingCulture.Spanish ? "dos puntos" : "colon")
                            : (culture == ProcessingCulture.Spanish ? "si no," : "otherwise,"));
                    }
                    else if (ternaryQuestions.Contains(index) && policy.SymbolMode != SymbolMode.Verbatim)
                    {
                        Append(sb, policy.SymbolMode == SymbolMode.Literal
                            ? LiteralOperatorWord("?", culture)
                            : (culture == ProcessingCulture.Spanish ? "si es cierto," : "if so,"));
                    }
                    else
                    {
                        Append(sb, NarrateOperator(token.Text, culture, policy));
                    }
                    break;

                case CodeTokenKind.Delimiter:
                    if (ternaryColons.Contains(index) && policy.SymbolMode != SymbolMode.Verbatim)
                    {
                        Append(sb, policy.SymbolMode == SymbolMode.Literal
                            ? (culture == ProcessingCulture.Spanish ? "dos puntos" : "colon")
                            : (culture == ProcessingCulture.Spanish ? "si no," : "otherwise,"));
                        break;
                    }
                    var delimiterText = NarrateDelimiter(token.Text, culture, policy);
                    // La coma se pega a la palabra anterior («a, b», no «a , b»);
                    // el siguiente token ya añade su espacio.
                    if (delimiterText == ",") sb.Append(',');
                    else Append(sb, delimiterText);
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
            // la mayúscula porque el límite pertenece a un acrónimo. Si tras la
            // mayúscula de inicio viene otra mayúscula, es un acrónimo completo
            // ('myHTTPResponse' -> 'my HTTP Response', no 'my hTTP Response').
            var acronymRun = char.IsUpper(current) && i + 1 < part.Length && char.IsUpper(part[i + 1]);
            sb.Append(lowerToUpper && !acronymRun ? char.ToLowerInvariant(current) : current);
        }
        return sb.ToString();
    }

    /// <summary>Un token de regex JS llega como String ('/ab+c/gi').</summary>
    private static bool IsRegexLiteral(string text) =>
        text.Length >= 2 && text[0] == '/' && text.LastIndexOf('/') > 0;

    private static string RegexNarration(string text, ProcessingCulture culture)
    {
        var lastSlash = text.LastIndexOf('/');
        var pattern = text[1..lastSlash];
        var flags = text[(lastSlash + 1)..];
        var label = culture == ProcessingCulture.Spanish ? "expresión regular " : "regular expression ";
        // Sin banderas pegadas al patrón ('ab/gi' se oía como una palabra).
        return flags.Length == 0 ? label + pattern : $"{label}{pattern} con banderas {flags}";
    }

    private static string ReadString(string text, NarrationPolicy policy, ProcessingCulture culture,
        int nestingDepth = 0)
    {
        if (!policy.ReadStrings)
            return culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string";

        var i = 0;
        while (i < text.Length && CodeVocabulary.StringPrefixCharacters.IndexOf(text[i]) >= 0) i++;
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
            var narrated = NarrateTokens(SourceLexer.Tokenize(holeText, "generic"), culture, policy,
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

    private static string NarrateOperator(string op, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolExceptions?.Contains(op) == true)
            return LiteralOperatorWord(op, culture);

        if (policy.SymbolMode == SymbolMode.Verbatim)
            return op;

        if (policy.SymbolMode == SymbolMode.Literal)
            return LiteralOperatorWord(op, culture);

        // En modo Omit los operadores se pronuncian: eliminarlos cambiaría el significado.
        return OperatorWord(op, culture);
    }

    /// <summary>
    /// Nombre hablado del símbolo («signo de más»). El catálogo literal solo
    /// cubre símbolos de un carácter; los operadores compuestos habituales
    /// tienen nombre propio aquí y el resto cae a su palabra interpretada.
    /// </summary>
    internal static string LiteralOperatorWord(string op, ProcessingCulture culture)
    {
        var multi = op switch
        {
            "++" => culture == ProcessingCulture.Spanish ? "signo de más doble" : "double plus sign",
            "--" => culture == ProcessingCulture.Spanish ? "signo de menos doble" : "double minus sign",
            "&&" => culture == ProcessingCulture.Spanish ? "y comercial doble" : "double ampersand",
            "||" => culture == ProcessingCulture.Spanish ? "doble barra vertical" : "double vertical bar",
            ">=" => culture == ProcessingCulture.Spanish ? "mayor o igual que" : "greater than or equal to",
            "<=" => culture == ProcessingCulture.Spanish ? "menor o igual que" : "less than or equal to",
            "==" => culture == ProcessingCulture.Spanish ? "signo de igualdad doble" : "double equals sign",
            "!=" => culture == ProcessingCulture.Spanish ? "signo de desigualdad" : "not-equal sign",
            "<>" => culture == ProcessingCulture.Spanish ? "signo de desigualdad" : "not-equal sign",
            "=>" => culture == ProcessingCulture.Spanish ? "flecha" : "arrow",
            "->" => culture == ProcessingCulture.Spanish ? "flecha" : "arrow",
            "::" => culture == ProcessingCulture.Spanish ? "doble dos puntos" : "double colon",
            ":=" => culture == ProcessingCulture.Spanish ? "dos puntos e igual" : "colon equals",
            "+=" => culture == ProcessingCulture.Spanish ? "signo de más igual" : "plus-equals sign",
            "-=" => culture == ProcessingCulture.Spanish ? "signo de menos igual" : "minus-equals sign",
            "*=" => culture == ProcessingCulture.Spanish ? "signo de multiplicación igual" : "times-equals sign",
            "/=" => culture == ProcessingCulture.Spanish ? "signo de división igual" : "divided-by-equals sign",
            "%=" => culture == ProcessingCulture.Spanish ? "signo de módulo igual" : "modulo-equals sign",
            "&=" => culture == ProcessingCulture.Spanish ? "signo y bit a bit igual" : "bitwise-and-equals sign",
            "|=" => culture == ProcessingCulture.Spanish ? "barra vertical igual" : "vertical-bar-equals sign",
            "^=" => culture == ProcessingCulture.Spanish ? "xor igual" : "xor-equals sign",
            "**" => culture == ProcessingCulture.Spanish ? "doble asterisco" : "double asterisk",
            "**=" => culture == ProcessingCulture.Spanish ? "doble asterisco e igual" : "double asterisk equals",
            "<<" => culture == ProcessingCulture.Spanish ? "doble signo menor que" : "double less-than sign",
            ">>" => culture == ProcessingCulture.Spanish ? "doble signo mayor que" : "double greater-than sign",
            "<<=" => culture == ProcessingCulture.Spanish ? "doble signo menor que e igual" : "double less-than equals",
            ">>=" => culture == ProcessingCulture.Spanish ? "doble signo mayor que e igual" : "double greater-than equals",
            ">>>" => culture == ProcessingCulture.Spanish ? "triple signo mayor que" : "triple greater-than sign",
            "??" => culture == ProcessingCulture.Spanish ? "doble signo de interrogación" : "double question mark",
            "??=" => culture == ProcessingCulture.Spanish ? "doble signo de interrogación e igual" : "double question mark equals",
            "?." => culture == ProcessingCulture.Spanish ? "signo de interrogación y punto" : "question mark dot",
            "&&=" => culture == ProcessingCulture.Spanish ? "y comercial doble e igual" : "double ampersand equals",
            "||=" => culture == ProcessingCulture.Spanish ? "doble barra vertical e igual" : "double vertical bar equals",
            "..." => culture == ProcessingCulture.Spanish ? "puntos suspensivos" : "ellipsis",
            ".." => culture == ProcessingCulture.Spanish ? "doble punto" : "double dot",
            "!==" => culture == ProcessingCulture.Spanish ? "signo de desigualdad estricta" : "strict not-equal sign",
            "===" => culture == ProcessingCulture.Spanish ? "signo de igualdad estricta" : "strict equals sign",
            _ => null
        };
        if (multi is not null) return multi;

        if (op.Length == 1 && SymbolCatalog.TryGet(op[0], out var definition))
            return definition.Literal(culture).Trim();

        // Repetición del mismo símbolo ('>>'): nombre del símbolo base.
        if (op.Length > 1 && op.All(c => c == op[0]) &&
            SymbolCatalog.TryGet(op[0], out var repeated))
            return repeated.Literal(culture).Trim();

        return OperatorWord(op, culture);
    }

    private static string NarrateDelimiter(string symbol, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolMode is SymbolMode.Verbatim or SymbolMode.Literal ||
            policy.SymbolExceptions?.Contains(symbol) == true)
            return SymbolCatalog.TryGet(symbol[0], out var definition)
                ? definition.Literal(culture)
                : symbol;

        // La coma separa elementos (argumentos, columnas, elementos de una
        // lista): se conserva el carácter para que el TTS haga la pausa en el
        // límite correcto en vez de leer «a b» como una sola cosa.
        if (symbol == ",")
            return ",";

        // Paréntesis, llaves, corchetes y punto y coma estructurales no se leen.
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
