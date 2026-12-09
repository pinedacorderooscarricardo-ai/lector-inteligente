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
    private static readonly HashSet<string> ReservedWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default",
        "break", "continue", "return", "yield", "def", "class", "interface", "struct", "enum",
        "record", "function",
        "import", "from", "using", "include", "require", "package", "try", "catch", "except",
        "finally", "throw", "raise", "with", "as", "in", "of", "is", "not", "and", "or", "new",
        "delete", "public", "private", "protected", "static", "const", "let", "var", "final",
        "void", "int", "string", "bool", "double", "float", "long", "char", "object", "auto",
        "null", "None", "true", "false", "undefined", "async", "await", "this", "self", "super",
        "extends", "implements", "namespace", "template", "typedef", "select", "insert", "update",
        "set", "values", "create", "table", "where", "join", "group", "order", "by", "echo",
        "then", "fi", "done", "export", "type", "readonly"
    };

    // Ordenado por longitud: el operador más largo gana siempre.
    private static readonly string[] Operators =
    [
        ">>>=", "<<=", ">>=", "??=", "**=", "===", "!==", "&&=", "||=", ">>>",
        "<<", ">>", "<=", ">=", "==", "!=", "<>", "&&", "||", "++", "--",
        "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??", "?.",
        "=>", "->", "::", "**", ":=", "...", "..",
        "+", "-", "*", "/", "%", "=", "<", ">", "!", "&", "|", "^", "~", "?", "\\"
    ];

    private static readonly HashSet<string> ContinuationOperators = new(StringComparer.Ordinal)
    {
        "+", "-", "*", "/", "=", "&&", "||", "?", "=>", ",", ".", "\\", "??", "**",
        "+=", "-=", "*=", "/=", "%=", ":=", "|", "&",
        "==", "!=", "<>", ">=", "<=", "===", "!==", "%", "^", ">>", "<<"
    };

    private const string StringPrefixCharacters = "rRbBuUfF$@";

    public static List<CodeToken> Tokenize(string source, string? languageId)
    {
        var profile = LexerProfile.For(languageId);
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
                (char.IsLetter(source[i + 1]) || source[i + 1] == '_'))
            {
                i += 2;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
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

            if (char.IsLetter(c) || c == '_' || (languageId == "csharp" && c == '@' && i + 1 < source.Length &&
                (char.IsLetter(source[i + 1]) || source[i + 1] == '_')))
            {
                i++;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
                var word = source[startToken..i];
                var kind = ReservedWords.Contains(word) ? CodeTokenKind.Keyword : CodeTokenKind.Identifier;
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
    /// Palabras que abren un bloque. Se usan para decidir si una llave pertenece a una
    /// estructura (y por tanto separa el encabezado del cuerpo) o a un literal (objeto,
    /// inicializador), que debe permanecer en una sola instrucción.
    /// </summary>
    private static readonly HashSet<string> BlockHeaderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default",
        "try", "catch", "except", "finally", "with", "class", "interface", "struct", "enum",
        "record", "def", "function", "fn", "namespace"
    };

    /// <summary>
    /// Agrupa tokens en instrucciones lógicas sin perder el texto original. La separación
    /// es contextual: respeta paréntesis, corchetes, llaves, cadenas y comentarios (estos
    /// últimos ya son tokens indivisibles) y distingue el encabezado de un bloque de su
    /// cuerpo, incluso cuando ambos están en la misma línea.
    /// </summary>
    public static List<CodeStatementSpan> SplitStatements(string source, IReadOnlyList<CodeToken> tokens,
        string? language = null)
    {
        // SQL y CSS necesitan un criterio propio: en SQL el salto de línea no separa
        // sentencias y en CSS el selector debe conservar sus declaraciones.
        if (language == "sql")
            return SplitSqlStatements(source, tokens);
        if (language == "css")
            return SplitCssStatements(source, tokens);
        return SplitGenericStatements(source, tokens, markup: language is "html" or "xml");
    }

    /// <summary>
    /// SQL: los saltos de línea no separan sentencias; solo el punto y coma en
    /// el nivel superior. Los cuerpos <c>BEGIN … END</c> de procedimientos se
    /// conservan como una sola sentencia (sus ';' internos no cortan; los
    /// <c>CASE … END</c> anidados se cuentan aparte) y una línea <c>GO</c>
    /// separa lotes aunque no haya ';'.
    /// </summary>
    private static List<CodeStatementSpan> SplitSqlStatements(string source,
        IReadOnlyList<CodeToken> tokens)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var parenDepth = 0;
        var beginDepth = 0;
        var caseDepth = 0;
        var atLineStart = true;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == CodeTokenKind.NewLine)
            {
                atLineStart = true;
                continue;
            }

            // Separador de lote 'GO' en su propia línea (T-SQL).
            if (token.IsWord("go") && atLineStart)
            {
                Flush(source, current, statements);
                atLineStart = false;
                continue;
            }
            atLineStart = false;

            if (token.Is("(") || token.Is("["))
                parenDepth++;
            else if (token.Is(")") || token.Is("]"))
                parenDepth = Math.Max(0, parenDepth - 1);

            if (token.IsWord("case"))
                caseDepth++;
            else if (token.IsWord("begin") && caseDepth == 0 &&
                     !NextMeaningfulIs(tokens, index + 1, ";"))
                // 'BEGIN;' (transacción) no abre cuerpo; 'BEGIN ... END' sí.
                beginDepth++;
            else if (token.IsWord("end"))
            {
                if (caseDepth > 0) caseDepth--;
                else if (beginDepth > 0) beginDepth--;
            }

            current.Add(token);
            if (token.Is(";") && parenDepth == 0 && beginDepth == 0 && caseDepth == 0)
                Flush(source, current, statements);
        }

        Flush(source, current, statements);
        return statements;
    }

    private static bool NextMeaningfulIs(IReadOnlyList<CodeToken> tokens, int start, string text)
    {
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].Kind is CodeTokenKind.Comment or CodeTokenKind.NewLine) continue;
            return tokens[i].Is(text);
        }
        return false;
    }

    /// <summary>
    /// CSS: un selector y sus declaraciones forman una sola instrucción. Las reglas
    /// <c>@media</c> se separan en cabecera y bloques internos para no narrar su
    /// contenido como un único texto técnico.
    /// </summary>
    private static List<CodeStatementSpan> SplitCssStatements(string source,
        IReadOnlyList<CodeToken> tokens)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var depth = 0;
        var frameDepth = 0;
        var blockOpen = false;

        foreach (var token in tokens)
        {
            if (token.Kind == CodeTokenKind.NewLine)
                continue;

            if (token.Is("{"))
            {
                depth++;
                current.Add(token);
                blockOpen = true;
                // La cabecera de una at-rule termina en '{'; su contenido se narra
                // aparte (selectores o declaraciones). Vale también anidada
                // (@media dentro de @supports), no solo en el nivel superior.
                if (FirstMeaningful(current)?.Is("@") == true)
                {
                    Flush(source, current, statements);
                    blockOpen = false;
                    frameDepth = depth;
                }
                continue;
            }

            if (token.Is("}"))
            {
                current.Add(token);
                depth = Math.Max(0, depth - 1);
                if (blockOpen)
                {
                    Flush(source, current, statements);
                    blockOpen = false;
                    frameDepth = depth;
                }
                else if (depth < frameDepth)
                {
                    frameDepth = depth;
                    Flush(source, current, statements);
                }
                continue;
            }

            if (token.Is(";"))
            {
                current.Add(token);
                if (!blockOpen && depth == frameDepth)
                    Flush(source, current, statements);
                continue;
            }

            current.Add(token);
        }

        Flush(source, current, statements);
        return statements;
    }

    private static List<CodeStatementSpan> SplitGenericStatements(string source,
        IReadOnlyList<CodeToken> tokens, bool markup)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var parenDepth = 0;
        // Por cada '{' se guarda si abre un bloque de control/función o un literal.
        var braces = new List<bool>();
        var literalBraces = 0;
        // En HTML/XML un atributo puede ocupar varias líneas: no se corta la
        // etiqueta hasta encontrar su '>'.
        var insideTag = false;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == CodeTokenKind.NewLine)
            {
                var meaningful = LastMeaningful(current);
                // Dentro de un literal '{' (objeto, diccionario, inicializador)
                // el salto de línea no separa: los miembros van en líneas propias.
                if (parenDepth == 0 && literalBraces == 0 && !insideTag &&
                    (meaningful is null || !Continues(meaningful)))
                    Flush(source, current, statements);
                continue;
            }

            if (markup && token.Is("<") && StartsMarkupTag(tokens, index) && !insideTag)
            {
                insideTag = true;
                // Texto suelto antes de una etiqueta: instrucción propia. Si el
                // span ya empieza con '<' es una apertura con contenido inline
                // ('<p>Hola</p>'): se conserva junto a su cierre.
                if (HasMeaningful(current) && FirstMeaningful(current) is { } fm && !fm.Is("<"))
                    Flush(source, current, statements);
            }
            else if (markup && token.Is(">") && insideTag)
            {
                insideTag = false;
                current.Add(token);
                // Etiqueta completa seguida de otra etiqueta: se cierra el span
                // para no perder las etiquetas interiores anidadas en la línea.
                var nextIndex = index + 1;
                while (nextIndex < tokens.Count && tokens[nextIndex].Kind == CodeTokenKind.Comment)
                    nextIndex++;
                if (nextIndex < tokens.Count && tokens[nextIndex].Is("<") &&
                    StartsMarkupTag(tokens, nextIndex))
                    Flush(source, current, statements);
                continue;
            }

            if (token.Is("(") || token.Is("["))
                parenDepth++;
            else if (token.Is(")") || token.Is("]"))
                parenDepth = Math.Max(0, parenDepth - 1);

            // La etiqueta de un 'case'/'default' termina en ':' y su cuerpo se narra
            // como instrucciones independientes, aunque esté en la misma línea.
            if (token.Is(":") && parenDepth == 0 && IsCaseHeader(current))
            {
                current.Add(token);
                Flush(source, current, statements);
                continue;
            }

            if (token.Is("{"))
            {
                // Dentro de un literal ya abierto, toda llave anidada es literal.
                // Una llave SIN tokens antes ('{\n' estilo Allman tras el
                // encabezado ya separado) abre un bloque: tratarla como literal
                // suprimiría el corte por línea y agruparía todo el cuerpo.
                var isBlock = literalBraces == 0 &&
                              (IsBlockHeader(current) || !HasMeaningful(current));
                braces.Add(isBlock);
                if (!isBlock) literalBraces++;
                current.Add(token);
                if (isBlock)
                    Flush(source, current, statements); // el encabezado termina en '{'
                continue;
            }

            if (token.Is("}"))
            {
                var wasBlock = braces.Count > 0 && braces[^1];
                if (braces.Count > 0) braces.RemoveAt(braces.Count - 1);
                if (!wasBlock && literalBraces > 0) literalBraces--;
                // El cuerpo de un bloque de una sola línea se cierra antes de la llave:
                // 'if (a) { uno(); }' -> encabezado, 'uno();' y '}'.
                if (wasBlock && HasMeaningful(current))
                    Flush(source, current, statements);
                current.Add(token);
                if (wasBlock)
                    Flush(source, current, statements);
                continue;
            }

            // ';' separa instrucciones salvo dentro de paréntesis (for) o de literales.
            if (token.Is(";") && parenDepth == 0 && literalBraces == 0)
            {
                current.Add(token);
                Flush(source, current, statements);
                continue;
            }

            current.Add(token);
        }

        Flush(source, current, statements);
        return statements;
    }

    /// <summary>Solo '<' seguido inmediatamente de nombre, '/', '!' o '?' abre etiqueta.</summary>
    private static bool StartsMarkupTag(IReadOnlyList<CodeToken> tokens, int index)
    {
        if (index + 1 >= tokens.Count) return false;
        var next = tokens[index + 1];
        if (next.Start != tokens[index].End) return false;
        return next.Kind == CodeTokenKind.Identifier || next.Is("/") || next.Is("!") || next.Is("?");
    }

    private static bool IsBlockHeader(List<CodeToken> current)
    {
        var first = FirstMeaningful(current);
        if (first is null) return false;
        if (BlockHeaderWords.Contains(first.Text)) return true;
        // Con modificadores por delante ('public class Demo {', 'export
        // default class X {'): la palabra de bloque no es la primera. Sin
        // esto la llave se trataba como literal y agrupaba todo el cuerpo.
        if (current.Any(t => t.Kind == CodeTokenKind.Keyword && BlockHeaderWords.Contains(t.Text)))
            return true;
        var last = LastMeaningful(current);
        if (last is null) return false;
        // 'const x: { ... }' (TS) y 'x = { ... }': la llave tras ':' abre un
        // literal de tipo/objeto, no un bloque. Los bloques con ':' legítimos
        // (case, etiquetas) ya quedaron cubiertos por BlockHeaderWords.
        if (last.Is(":") &&
            (first.IsWord("const") || first.IsWord("let") || first.IsWord("var") ||
             current.Any(t => t.Is("="))))
            return false;
        // Funciones, métodos, switch y flechas: '... ) {' / '... => {' / '... : {'.
        return last.Is(")") || last.Is(":") || last.Is("=>");
    }

    /// <summary>La instrucción actual es la etiqueta 'case ...' o 'default'.</summary>
    private static bool IsCaseHeader(List<CodeToken> current)
    {
        var first = FirstMeaningful(current);
        return first is not null && (first.IsWord("case") || first.IsWord("default"));
    }

    private static bool HasMeaningful(List<CodeToken> tokens)
    {
        foreach (var token in tokens)
            if (token.Kind != CodeTokenKind.Comment) return true;
        return false;
    }

    private static CodeToken? FirstMeaningful(List<CodeToken> tokens)
    {
        foreach (var token in tokens)
            if (token.Kind != CodeTokenKind.Comment) return token;
        return null;
    }

    private static void Flush(string source, List<CodeToken> current, List<CodeStatementSpan> statements)
    {
        if (current.Count == 0) return;

        string? commentTail = null;
        var meaningful = current.Where(t => t.Kind != CodeTokenKind.Comment).ToList();
        var comments = current.Where(t => t.Kind == CodeTokenKind.Comment).ToList();
        if (comments.Count > 0 && meaningful.Count > 0)
        {
            // Comentario al final de una instrucción con código: se narra por separado.
            commentTail = string.Join(" ", comments.Select(t => t.Text));
        }

        // La instrucción conserva sus propios tokens: 'current' se reutiliza y se vacía
        // para la siguiente instrucción, por lo que nunca debe compartir la lista.
        var tokens = meaningful.Count > 0 ? meaningful : current.ToList();
        var first = tokens[0];
        var last = tokens[^1];
        var text = last.End <= source.Length && first.Start <= last.End
            ? source[first.Start..last.End]
            : string.Join(" ", tokens.Select(t => t.Text));

        statements.Add(new CodeStatementSpan(first.Line, text, tokens, commentTail));
        current.Clear();
    }

    private static CodeToken? LastMeaningful(List<CodeToken> tokens)
    {
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Kind != CodeTokenKind.Comment)
                return tokens[i];
        return null;
    }

    private static bool Continues(CodeToken token) =>
        ContinuationOperators.Contains(token.Text) ||
        // Operadores con palabra clave (Python): 'x = a and\ny', 'for i in\nxs'.
        (token.Kind == CodeTokenKind.Keyword &&
         (token.IsWord("and") || token.IsWord("or") || token.IsWord("in") || token.IsWord("is")));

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

    private static bool IsPrefixedString(string source, int index, LexerProfile profile)
    {
        var i = index;
        while (i < source.Length && StringPrefixCharacters.IndexOf(source[i]) >= 0) i++;
        if (i == index || i >= source.Length) return false;
        return IsQuote(source[i], profile.Quotes);
    }

    private static (string Text, int End, int NewLines) ReadString(string source, int start, LexerProfile profile)
    {
        var i = start;
        var prefixEnd = i;
        while (prefixEnd < source.Length && StringPrefixCharacters.IndexOf(source[prefixEnd]) >= 0) prefixEnd++;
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
                i = ConsumeInterpolationHole(source, i + holeStart, profile, ref newLines);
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
    private static int ConsumeInterpolationHole(string source, int i, LexerProfile profile, ref int newLines)
    {
        var depth = 1;
        while (i < source.Length && depth > 0)
        {
            var c = source[i];
            if (c == '"' || c == '\'' || c == '`')
            {
                var (_, nestedEnd, nestedLines) = ReadString(source, i, profile);
                newLines += nestedLines;
                i = nestedEnd;
                continue;
            }
            if (c == '\\' && i + 1 < source.Length)
            {
                i += 2;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}') depth--;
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
