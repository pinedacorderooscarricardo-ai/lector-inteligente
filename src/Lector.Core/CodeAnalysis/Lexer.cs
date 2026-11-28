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

    public static LexerProfile For(string? languageId) => languageId?.ToLowerInvariant() switch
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
            Quotes = ['\'', '"', '`']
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
            TripleQuotes = true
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
        "if", "else", "elif", "for", "while", "do", "switch", "case", "default", "break", "continue",
        "return", "yield", "def", "class", "interface", "struct", "enum", "record", "function",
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
        ">>>=", "<<=", ">>=", "??=", "**=", "===", "!==", ">>>",
        "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "++", "--",
        "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??", "?.",
        "=>", "->", "::", "**", ":=", "...", "..",
        "+", "-", "*", "/", "%", "=", "<", ">", "!", "&", "|", "^", "~", "?", "\\"
    ];

    private static readonly HashSet<string> ContinuationOperators = new(StringComparer.Ordinal)
    {
        "+", "-", "*", "/", "=", "&&", "||", "?", "=>", ",", ".", "\\", "??", "**",
        "+=", "-=", "*=", "/=", "%=", ":=", "|", "&"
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
                // en 1..10 el segundo '.' es el operador de rango.
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) ||
                       (source[i] == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])))) i++;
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
        "if", "else", "elif", "for", "while", "do", "switch", "case", "default", "try",
        "catch", "except", "finally", "with", "class", "interface", "struct", "enum",
        "record", "def", "function", "fn"
    };

    /// <summary>
    /// Agrupa tokens en instrucciones lógicas sin perder el texto original. La separación
    /// es contextual: respeta paréntesis, corchetes, llaves, cadenas y comentarios (estos
    /// últimos ya son tokens indivisibles) y distingue el encabezado de un bloque de su
    /// cuerpo, incluso cuando ambos están en la misma línea.
    /// </summary>
    public static List<CodeStatementSpan> SplitStatements(string source, IReadOnlyList<CodeToken> tokens)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var parenDepth = 0;
        // Por cada '{' se guarda si abre un bloque de control/función o un literal.
        var braces = new List<bool>();
        var literalBraces = 0;

        foreach (var token in tokens)
        {
            if (token.Kind == CodeTokenKind.NewLine)
            {
                var meaningful = LastMeaningful(current);
                if (parenDepth == 0 && (meaningful is null || !Continues(meaningful)))
                    Flush(source, current, statements);
                continue;
            }

            if (token.Is("(") || token.Is("["))
                parenDepth++;
            else if (token.Is(")") || token.Is("]"))
                parenDepth = Math.Max(0, parenDepth - 1);

            if (token.Is("{"))
            {
                var isBlock = IsBlockHeader(current);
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

    private static bool IsBlockHeader(List<CodeToken> current)
    {
        var first = FirstMeaningful(current);
        if (first is null) return false;
        if (BlockHeaderWords.Contains(first.Text)) return true;
        var last = LastMeaningful(current);
        // Funciones, métodos, switch y flechas: '... ) {' / '... => {' / '... : {'.
        return last is not null && (last.Is(")") || last.Is(":") || last.Is("=>"));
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

    private static bool Continues(CodeToken token) => ContinuationOperators.Contains(token.Text);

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
        var previous = LastMeaningful(tokens);
        if (previous is null)
            return true;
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
        var triple = profile.TripleQuotes && Array.IndexOf(profile.TripleQuoteChars, quote) >= 0 &&
                     prefixEnd + 2 < source.Length &&
                     source[prefixEnd + 1] == quote && source[prefixEnd + 2] == quote;
        var quoteLength = triple ? 3 : 1;
        i = prefixEnd + quoteLength;
        var newLines = 0;

        while (i < source.Length)
        {
            if (!raw && source[i] == '\\' && i + 1 < source.Length)
            {
                if (source[i + 1] == '\r' || source[i + 1] == '\n') newLines++;
                i += 2;
                continue;
            }
            // En cadenas textuales de C# una comilla doblada es una comilla literal,
            // no el final de la cadena (@"di ""hola""").
            if (verbatim && source[i] == quote && i + 1 < source.Length && source[i + 1] == quote)
            {
                i += 2;
                continue;
            }
            if (source[i] == quote && (!triple || i + 2 < source.Length &&
                source[i + 1] == quote && source[i + 2] == quote))
            {
                i += quoteLength;
                return (source[start..i], i, newLines);
            }
            if (!triple && !verbatim && !profile.MultiLineQuotes &&
                (source[i] == '\r' || source[i] == '\n'))
                break; // cadena sin cerrar: se conserva el contenido disponible
            if (source[i] == '\n') newLines++;
            i++;
        }

        return (source[start..i], i, newLines);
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
