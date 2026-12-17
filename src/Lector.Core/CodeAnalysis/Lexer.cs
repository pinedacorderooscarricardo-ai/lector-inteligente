using System.Text;

namespace Lector.Core.CodeAnalysis;

/// <summary>Clase de un token léxico. Las cadenas y comentarios son un único token indivisible.</summary>
internal enum CodeTokenKind
{
    Identifier,
    Keyword,
    Number,
    String,
    Comment,
    Operator,
    Delimiter,
    NewLine,
    Other
}

/// <summary>Token con posiciones absolutas sobre el texto original.</summary>
internal sealed record CodeToken(CodeTokenKind Kind, string Text, int Line, int Start, int End)
{
    public bool Is(string value) => string.Equals(Text, value, StringComparison.Ordinal);

    public bool IsWord(string value) =>
        Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
        string.Equals(Text, value, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Perfil léxico por familia de lenguaje. Sin dependencias externas.</summary>
internal sealed class LexerProfile
{
    public string[] LineComments { get; init; } = ["//"];
    public (string Open, string Close)[] BlockComments { get; init; } = [("/*", "*/")];
    public char[] Quotes { get; init; } = ['"', '\''];
    public bool TripleQuotes { get; init; }
    /// <summary>Comillas que admiten forma triple cuando <see cref="TripleQuotes"/> está activo.</summary>
    public char[] TripleQuoteChars { get; init; } = ['"', '\''];
    public bool MultiLineQuotes { get; init; }
    public bool DollarVariables { get; init; }
    /// <summary>JS/TS: '/' es inicio de regex según el token anterior.</summary>
    public bool RegexLiterals { get; init; }
    /// <summary>SQL: '' dentro de una cadena es una comilla escapada (O''Brien).</summary>
    public bool DoubledQuoteEscape { get; init; }
    /// <summary>C#: cadenas raw con 3+ comillas; el cierre exige el mismo run.</summary>
    public bool RawQuoteRuns { get; init; }

    public static LexerProfile For(string? languageId) => LanguageDetector.NormalizeLanguageId(languageId) switch
    {
        // Python no tiene comentarios de bloque: las comillas triples son cadenas
        // (docstrings incluidos). Registrarlas como BlockComments hacía que el
        // reconocimiento de comentarios, que va antes que el de cadenas, se las
        // apropiara y que desaparecieran cuando ReadComments=false.
        "python" => new LexerProfile
        {
            LineComments = ["#"],
            BlockComments = [],
            TripleQuotes = true
        },
        "sql" => new LexerProfile
        {
            LineComments = ["--"],
            BlockComments = [("/*", "*/")],
            Quotes = ['\'', '"', '`'],
            DoubledQuoteEscape = true
        },
        "html" or "xml" => new LexerProfile
        {
            LineComments = [],
            BlockComments = [("<!--", "-->")],
            Quotes = ['"', '\'']
        },
        "css" => new LexerProfile
        {
            LineComments = [],
            BlockComments = [("/*", "*/")],
            Quotes = ['"', '\'']
        },
        "json" => new LexerProfile
        {
            LineComments = ["//"],
            BlockComments = [("/*", "*/")],
            Quotes = ['"']
        },
        "bash" => new LexerProfile
        {
            LineComments = ["#"],
            BlockComments = [],
            DollarVariables = true
        },
        "php" => new LexerProfile
        {
            LineComments = ["//", "#"],
            BlockComments = [("/*", "*/")],
            DollarVariables = true
        },
        "ruby" => new LexerProfile
        {
            LineComments = ["#"],
            BlockComments = [],
            Quotes = ['"', '\'']
        },
        "csharp" or "java" or "c" or "cpp" => new LexerProfile
        {
            // '#' y '--' no son comentarios en estos lenguajes: '#' inicia una
            // directiva del preprocesador y '--' es el operador de decremento.
            LineComments = ["//"],
            BlockComments = [("/*", "*/")],
            Quotes = ['"', '\''],
            TripleQuotes = true,
            // Solo C# tiene cadenas raw de 3+ comillas (Java usa text blocks
            // de exactamente tres): el run variable se activa por idioma.
            RawQuoteRuns = LanguageDetector.NormalizeLanguageId(languageId) == "csharp"
        },
        "javascript" or "typescript" => new LexerProfile
        {
            LineComments = ["//"],
            BlockComments = [("/*", "*/")],
            Quotes = ['"', '\'', '`'],
            // Solo comillas dobles/simples: '`' ya es multilínea por sí misma.
            TripleQuotes = true,
            TripleQuoteChars = ['"', '\''],
            MultiLineQuotes = true, // plantillas `...` pueden abarcar líneas
            RegexLiterals = true
        },
        _ => new LexerProfile
        {
            // '#' solo se considera comentario en los perfiles que lo declaran
            // explícitamente (Python, bash, PHP y Ruby).
            LineComments = ["//"],
            BlockComments = [("/*", "*/"), ("<!--", "-->")],
            Quotes = ['"', '\'', '`']
        }
    };
}

/// <summary>
/// Única fuente de palabras reservadas del análisis: el lexer clasifica con
/// <see cref="All"/> y el detector construye su evidencia por familia desde
/// estos subconjuntos, sin repetir diccionarios. Las palabras de evidencia
/// que NO son reservadas (p. ej. «cout» en C++ o «color» en CSS) viven solo
/// en <see cref="LanguageDetector"/>: no son palabras clave de ningún lenguaje.
/// </summary>
internal static class KeywordTable
{
    private static HashSet<string> Words(params string[] values) =>
        new(values, StringComparer.OrdinalIgnoreCase);

    /// <summary>Reservadas comunes a varias familias o atribuidas a ninguna en concreto.</summary>
    internal static readonly HashSet<string> Generic = Words(
        "if", "else", "for", "foreach", "while", "do", "switch", "case", "break", "continue",
        "record", "try", "throw", "as", "in", "of", "is", "not", "and", "or",
        "object", "auto", "null", "this", "super", "by");

    internal static readonly HashSet<string> Python = Words(
        "def", "class", "import", "from", "elif", "yield", "self", "None", "true", "false",
        "async", "await", "with", "raise", "except");

    internal static readonly HashSet<string> CSharp = Words(
        "using", "namespace", "interface", "struct", "public", "private", "protected", "static",
        "void", "var", "string", "int", "bool", "new", "readonly", "async", "await", "catch", "finally");

    internal static readonly HashSet<string> Java = Words(
        "public", "private", "protected", "interface", "static", "void", "final", "package",
        "import", "extends", "implements", "new", "catch", "finally");

    internal static readonly HashSet<string> JavaScript = Words(
        "const", "let", "var", "function", "export", "default", "import", "class", "async",
        "await", "new", "undefined");

    internal static readonly HashSet<string> TypeScript = Words(
        "interface", "type", "enum", "readonly", "implements", "extends", "private",
        "protected", "namespace");

    internal static readonly HashSet<string> CLike = Words(
        "include", "int", "char", "void", "struct", "const", "typedef", "return", "double",
        "float", "long");

    internal static readonly HashSet<string> Cpp = Words(
        "template", "class", "namespace", "string", "bool");

    internal static readonly HashSet<string> Sql = Words(
        "select", "from", "where", "insert", "values", "update", "set", "delete", "create",
        "table", "join", "group", "order");

    internal static readonly HashSet<string> Php = Words(
        "echo", "function", "class", "public", "private", "protected", "namespace", "include",
        "require");

    internal static readonly HashSet<string> Bash = Words(
        "echo", "export", "fi", "then", "done", "set");

    /// <summary>Unión de todas las familias: conjunto que usa el lexer para marcar Keyword.</summary>
    internal static readonly HashSet<string> All = BuildAll();

    private static HashSet<string> BuildAll()
    {
        var all = new HashSet<string>(Generic, StringComparer.OrdinalIgnoreCase);
        foreach (var family in new[] { Python, CSharp, Java, JavaScript, TypeScript, CLike, Cpp, Sql, Php, Bash })
            all.UnionWith(family);
        return all;
    }
}

/// <summary>Instrucción lógica resultante de agrupar tokens por líneas y equilibrio de paréntesis.</summary>
internal sealed record CodeStatementSpan(
    int Line,
    string Text,
    IReadOnlyList<CodeToken> Tokens,
    string? CommentTail = null);

/// <summary>
/// Analizador léxico manuscrito: reconoce identificadores, palabras reservadas, números,
/// cadenas, comentarios, operadores, delimitadores y símbolos. Los símbolos dentro de
/// cadenas o comentarios nunca se clasifican como operadores.
/// </summary>
internal static class SourceLexer
{
    // Las palabras reservadas viven en KeywordTable (fuente única compartida
    // con LanguageDetector). Aquí solo se consulta el conjunto completado.

    /// <summary>Inicio de identificador/palabra: letra Unicode o '_'. Regla única del lexer y del detector.</summary>
    internal static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    /// <summary>Continuación de identificador/palabra: letra o dígito Unicode o '_'.</summary>
    internal static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    // Ordenado por longitud: el operador más largo gana siempre.
    private static readonly string[] Operators =
    [
        ">>>=", "<<=", ">>=", "??=", "**=", "===", "!==", "&&=", "||=", ">>>",
        "<<", ">>", "<=", ">=", "==", "!=", "<>", "&&", "||", "++", "--",
        "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??", "?.",
        "=>", "->", "::", "**", ":=", "...", "..",
        "+", "-", "*", "/", "%", "=", "<", ">", "!", "&", "|", "^", "~", "?", "\\"
    ];

    public static List<CodeToken> Tokenize(string source, string? languageId)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Normalización ÚNICA al entrar: los perfiles y las comparaciones de
        // abajo trabajan siempre con ids canónicos ('C#'/'cs' → 'csharp').
        // Antes el identificador '@x' solo se reconocía con el literal
        // "csharp" sin normalizar y se partía en '@' + nombre con alias.
        var normalizedLanguage = LanguageDetector.NormalizeLanguageId(languageId);
        var profile = LexerProfile.For(normalizedLanguage);
        var tokens = new List<CodeToken>();
        var line = 1;
        var i = 0;

        while (i < source.Length)
        {
            var c = source[i];

            if (c == '\r' || c == '\n')
            {
                var start = i;
                if (c == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i += 2;
                else i++;
                tokens.Add(new CodeToken(CodeTokenKind.NewLine, "\n", line, start, i));
                line++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var startToken = i;

            // Comentarios de línea (antes que operadores: '//' y '--' podrían confundirse).
            var lineComment = MatchPrefix(source, i, profile.LineComments);
            if (lineComment is not null)
            {
                var end = i + lineComment.Length;
                while (end < source.Length && source[end] != '\r' && source[end] != '\n') end++;
                tokens.Add(new CodeToken(CodeTokenKind.Comment, source[i..end], line, i, end));
                i = end;
                continue;
            }

            // Comentarios multilinea / documentación.
            var block = MatchBlock(source, i, profile.BlockComments);
            if (block is not null)
            {
                var close = source.IndexOf(block.Value.Close, i + block.Value.Open.Length, StringComparison.Ordinal);
                var end = close < 0 ? source.Length : close + block.Value.Close.Length;
                var text = source[i..end];
                tokens.Add(new CodeToken(CodeTokenKind.Comment, text, line, i, end));
                line += CountNewLines(text);
                i = end;
                continue;
            }

            // Variable de shell/PHP: $nombre se mantiene como un solo identificador.
            if (profile.DollarVariables && c == '$' && i + 1 < source.Length &&
                IsIdentifierStart(source[i + 1]))
            {
                i += 2;
                while (i < source.Length && IsIdentifierPart(source[i])) i++;
                tokens.Add(new CodeToken(CodeTokenKind.Identifier, source[startToken..i], line, startToken, i));
                continue;
            }

            // Cadenas, incluyendo prefijos (f"", @"", $"", r''), triples y sin cerrar.
            if (IsQuote(c, profile.Quotes) || IsPrefixedString(source, i, profile))
            {
                var (text, end, newLines) = ReadString(source, i, profile);
                tokens.Add(new CodeToken(CodeTokenKind.String, text, line, startToken, end));
                line += newLines;
                i = end;
                continue;
            }

            if (IsIdentifierStart(c) || (normalizedLanguage == "csharp" && c == '@' && i + 1 < source.Length &&
                IsIdentifierStart(source[i + 1])))
            {
                i++;
                while (i < source.Length && IsIdentifierPart(source[i])) i++;
                var word = source[startToken..i];
                var kind = KeywordTable.All.Contains(word) ? CodeTokenKind.Keyword : CodeTokenKind.Identifier;
                tokens.Add(new CodeToken(kind, word, line, startToken, i));
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])))
            {
                var isHex = c == '0' && i + 1 < source.Length &&
                            (source[i + 1] == 'x' || source[i + 1] == 'X');
                i++;
                // Un '.' solo pertenece al número si va seguido de dígito:
                // en 1..10 el segundo '.' es el operador de rango. '_' (1_000_000)
                // y '\'' (1'000'000 en C++) entre dígitos forman parte del número.
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) ||
                       (source[i] == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])) ||
                       ((source[i] == '_' || source[i] == '\'') && i + 1 < source.Length &&
                        char.IsDigit(source[i + 1]) && i > startToken && char.IsDigit(source[i - 1])))) i++;
                // 1.2e-3: el signo del exponente pertenece al número. En 0xFE-1 la
                // 'E' es un dígito hexadecimal, no un exponente.
                if (!isHex && i < source.Length && (source[i] == '+' || source[i] == '-') && i > startToken &&
                    (source[i - 1] == 'e' || source[i - 1] == 'E'))
                {
                    i++;
                    while (i < source.Length && char.IsDigit(source[i])) i++;
                }
                tokens.Add(new CodeToken(CodeTokenKind.Number, source[startToken..i], line, startToken, i));
                continue;
            }

            if (profile.RegexLiterals && c == '/' && IsRegexStart(tokens))
            {
                var (regex, regexEnd) = ReadRegexLiteral(source, i);
                tokens.Add(new CodeToken(CodeTokenKind.String, regex, line, startToken, regexEnd));
                i = regexEnd;
                continue;
            }

            var op = MatchPrefix(source, i, Operators);
            if (op is not null)
            {
                i += op.Length;
                tokens.Add(new CodeToken(CodeTokenKind.Operator, op, line, startToken, i));
                continue;
            }

            if (c is '(' or ')' or '[' or ']' or '{' or '}' or ';' or ',' or ':' or '.')
            {
                i++;
                tokens.Add(new CodeToken(CodeTokenKind.Delimiter, c.ToString(), line, startToken, i));
                continue;
            }

            i++;
            tokens.Add(new CodeToken(CodeTokenKind.Other, c.ToString(), line, startToken, i));
        }

        return tokens;
    }

    /// <summary>
    /// Agrupa tokens en instrucciones lógicas. La implementación vive en
    /// <see cref="StatementSplitter"/>; este método conserva la firma histórica.
    /// </summary>
    public static List<CodeStatementSpan> SplitStatements(string source, IReadOnlyList<CodeToken> tokens,
        string? language = null) =>
        StatementSplitter.SplitStatements(source, tokens, language);

    private static bool IsQuote(char c, char[] quotes) => Array.IndexOf(quotes, c) >= 0;

    private static readonly HashSet<string> RegexPrefixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "return", "throw", "case", "delete", "typeof", "void", "yield", "await",
        "in", "of", "instanceof", "new", "else", "do"
    };

    /// <summary>
    /// En JS/TS una barra abre una expresión regular cuando lo que viene antes no
    /// puede ser un dividendo: operador, apertura de expresión/bloque, separador
    /// de sentencia o una palabra que espera una expresión.
    /// </summary>
    private static bool IsRegexStart(List<CodeToken> tokens)
    {
        // Se ignoran saltos de línea además de comentarios: un regex puede
        // abrir la línea siguiente a un '=' o un 'return' de la anterior.
        CodeToken? previous = null;
        for (var k = tokens.Count - 1; k >= 0; k--)
        {
            if (tokens[k].Kind is CodeTokenKind.Comment or CodeTokenKind.NewLine) continue;
            previous = tokens[k];
            break;
        }
        if (previous is null)
            return true;
        // Tras un ++/-- de posfijo lo que sigue es una división, no un regex.
        if (previous.Is("++") || previous.Is("--"))
            return false;
        if (previous.Kind == CodeTokenKind.Operator)
            return true;
        if (previous.Kind == CodeTokenKind.Delimiter &&
            (previous.Is("(") || previous.Is(",") || previous.Is("[") ||
             previous.Is("{") || previous.Is(":") || previous.Is(";")))
            return true;
        return RegexPrefixWords.Contains(previous.Text);
    }

    private static (string Text, int End) ReadRegexLiteral(string source, int start)
    {
        var i = start + 1;
        var inClass = false;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '\\' && i + 1 < source.Length)
            {
                i += 2;
                continue;
            }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                i++;
                break;
            }
            else if ((c == '\r' || c == '\n') && !inClass)
                break;
            i++;
        }
        while (i < source.Length && char.IsLetter(source[i])) i++; // banderas: g, i, m, u…
        return (source[start..i], i);
    }

    /// <summary>Longitud del prefijo de cadena (f, r, $, @…) en <paramref name="index"/>.</summary>
    private static int StringPrefixLength(string source, int index)
    {
        var i = index;
        while (i < source.Length && CodeVocabulary.StringPrefixCharacters.Contains(source[i])) i++;
        return i - index;
    }

    private static bool IsPrefixedString(string source, int index, LexerProfile profile)
    {
        var length = StringPrefixLength(source, index);
        var quoteIndex = index + length;
        if (length == 0 || quoteIndex >= source.Length) return false;
        return IsQuote(source[quoteIndex], profile.Quotes);
    }

    // Tope de anidación de interpolaciones. Sin él, `${`${`${…` recurre
    // mutuamente ReadString ↔ ConsumeInterpolationHole y desborda la pila
    // (StackOverflowException no capturable) con una entrada adversarial.
    private const int MaxInterpolationDepth = 32;

    private static (string Text, int End, int NewLines) ReadString(string source, int start,
        LexerProfile profile, int depth = 0)
    {
        var i = start;
        var prefixEnd = start + StringPrefixLength(source, start);
        var prefix = source[start..prefixEnd];
        // '@' (C#) y 'r' (Python) desactivan las secuencias de escape.
        var verbatim = prefix.Contains('@');
        var raw = verbatim || prefix.Contains('r') || prefix.Contains('R');
        var quote = source[prefixEnd];

        // Cadenas raw de C#: el run inicial (3+) fija la longitud del cierre.
        var quoteRun = 0;
        while (prefixEnd + quoteRun < source.Length && source[prefixEnd + quoteRun] == quote) quoteRun++;
        var rawRun = profile.RawQuoteRuns && quote == '"' && quoteRun >= 3;
        if (rawRun) raw = true;

        var triple = !rawRun && profile.TripleQuotes && Array.IndexOf(profile.TripleQuoteChars, quote) >= 0 &&
                     quoteRun >= 3;
        var quoteLength = rawRun ? quoteRun : triple ? 3 : 1;
        var multiLine = triple || rawRun || verbatim || quote == '`';
        // Interpolación: $ (C#/JS), f (Python) o plantilla con backticks.
        var interpolated = prefix.Contains('$') || prefix.Contains('f') || prefix.Contains('F') || quote == '`';
        i = prefixEnd + quoteLength;
        var newLines = 0;

        while (i < source.Length)
        {
            if (!raw && source[i] == '\\' && i + 1 < source.Length)
            {
                if (source[i + 1] == '\r' && i + 2 < source.Length && source[i + 2] == '\n')
                {
                    newLines++;
                    i += 3;
                    continue;
                }
                if (source[i + 1] == '\r' || source[i + 1] == '\n') newLines++;
                i += 2;
                continue;
            }

            // Agujero de interpolación: se consume entero (incluidas cadenas y
            // plantillas anidadas) para que sus comillas no cierren el literal.
            // "{{" es una llave literal en C# y en f-strings de Python.
            if (interpolated && source[i] == '{' && quote != '`' &&
                i + 1 < source.Length && source[i + 1] == '{')
            {
                i += 2;
                continue;
            }
            var holeStart = interpolated ? InterpolationHoleLength(source, i, quote) : 0;
            if (holeStart > 0)
            {
                i = ConsumeInterpolationHole(source, i + holeStart, profile, ref newLines, depth);
                continue;
            }

            // Comilla doblada dentro de verbatim de C# o de SQL: es contenido.
            if ((verbatim || profile.DoubledQuoteEscape) && source[i] == quote &&
                i + 1 < source.Length && source[i + 1] == quote && quoteLength == 1)
            {
                i += 2;
                continue;
            }
            if (source[i] == quote)
            {
                if (!triple && !rawRun)
                {
                    i++;
                    return (source[start..i], i, newLines);
                }
                var run = 0;
                while (i + run < source.Length && source[i + run] == quote) run++;
                if (run >= quoteLength)
                {
                    i += quoteLength;
                    return (source[start..i], i, newLines);
                }
            }
            if (!multiLine && (source[i] == '\r' || source[i] == '\n'))
                break; // cadena sin cerrar: se conserva el contenido disponible
            if (source[i] == '\n') newLines++;
            i++;
        }

        return (source[start..i], i, newLines);
    }

    /// <summary>Longitud del marcador que abre un agujero («{» o «${»), o 0 si no hay.</summary>
    private static int InterpolationHoleLength(string source, int i, char quote) =>
        quote == '`'
            ? source[i] == '$' && i + 1 < source.Length && source[i + 1] == '{' ? 2 : 0
            : source[i] == '{' ? 1 : 0;

    /// <summary>Consume un agujero de interpolación hasta su llave de cierre equilibrada.</summary>
    private static int ConsumeInterpolationHole(string source, int i, LexerProfile profile,
        ref int newLines, int depth)
    {
        var nesting = 1;
        while (i < source.Length && nesting > 0)
        {
            var c = source[i];
            if (c == '"' || c == '\'' || c == '`')
            {
                if (depth < MaxInterpolationDepth)
                {
                    var (_, nestedEnd, nestedLines) = ReadString(source, i, profile, depth + 1);
                    newLines += nestedLines;
                    i = nestedEnd;
                    continue;
                }
                // Demasiado anidado: la comilla se trata como contenido y el
                // agujero se cierra contando llaves. Se pierde precisión en un
                // documento patológico, nunca la estabilidad del proceso.
                i++;
                continue;
            }
            if (c == '\\' && i + 1 < source.Length)
            {
                i += 2;
                continue;
            }
            if (c == '{') nesting++;
            else if (c == '}') nesting--;
            if (c == '\n') newLines++;
            i++;
        }
        return i;
    }

    private static string? MatchPrefix(string source, int index, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (index + prefix.Length <= source.Length &&
                string.CompareOrdinal(source, index, prefix, 0, prefix.Length) == 0)
                return prefix;
        }
        return null;
    }

    private static (string Open, string Close)? MatchBlock(string source, int index,
        (string Open, string Close)[] blocks)
    {
        foreach (var block in blocks)
        {
            if (index + block.Open.Length <= source.Length &&
                string.CompareOrdinal(source, index, block.Open, 0, block.Open.Length) == 0)
                return block;
        }
        return null;
    }

    private static int CountNewLines(string text)
    {
        var count = 0;
        foreach (var c in text)
            if (c == '\n') count++;
        return count;
    }
}
