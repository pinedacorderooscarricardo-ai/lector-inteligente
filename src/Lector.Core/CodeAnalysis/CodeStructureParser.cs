using System.Text;
using Lector.Core.Configuration;

namespace Lector.Core.CodeAnalysis;

/// <summary>Estructura reconocida, todavía sin convertir en narración.</summary>
internal sealed record ParsedStatement(
    int Line,
    string Original,
    string Kind,
    IReadOnlyList<CodeToken> Tokens,
    int Depth = 0,
    string? Name = null,
    string? TypeName = null,
    string? Value = null,
    IReadOnlyList<CodeToken>? ValueTokens = null,
    IReadOnlyList<string>? Parts = null,
    IReadOnlyList<IReadOnlyList<CodeToken>>? PartTokens = null,
    string? Target = null,
    string? Operator = null,
    IReadOnlyList<string>? Parameters = null,
    bool WasFallback = false,
    string? CommentTail = null,
    string? SqlText = null,
    string? Tag = null,
    bool IsClosingTag = false,
    string? Attributes = null,
    string? Content = null,
    bool HasClosingTag = false,
    bool SelfClosing = false,
    bool IsOptional = false,
    string? Accessors = null,
    string? BaseList = null);

/// <summary>
/// Identifica declaraciones, funciones, clases, condicionales, bucles, importaciones,
/// retornos, excepciones y bloques anidados a partir de tokens, no de texto sin procesar.
/// Por eso una palabra clave dentro de una cadena o comentario nunca se interpreta
/// como estructura. Si no reconoce una construcción, conserva el contenido original en
/// una instrucción de reserva.
/// </summary>
internal static class CodeStructureParser
{
    private static readonly HashSet<string> ControlWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default", "try",
        "catch", "except", "finally", "return", "yield", "throw", "raise", "with", "break",
        "continue", "pass"
    };

    private static readonly HashSet<string> ModifierWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "public", "private", "protected", "static", "virtual", "override", "async", "final",
        "const", "extern", "readonly", "abstract", "sealed", "declare", "export", "default",
        "inline", "let", "var", "volatile", "synchronized", "native", "transient", "strictfp",
        "register"
    };

    /// <summary>Palabras que nunca son el nombre de una función declarada.</summary>
    private static readonly HashSet<string> NonFunctionPrefixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "await", "new", "throw", "return", "case", "else", "do", "try", "catch", "finally",
        "switch", "using", "import", "include", "sizeof", "typeof", "nameof", "foreach"
    };

    private static readonly HashSet<string> ImportWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "using", "import", "from", "include", "require", "package"
    };

    private static readonly HashSet<string> SqlStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "insert", "update", "delete", "create", "alter", "drop"
    };

    private static readonly HashSet<string> AssignmentOperators = new(StringComparer.Ordinal)
    {
        "=", "+=", "-=", "*=", "/=", "%=", "??=", "&=", "|=", "^=",
        "<<=", ">>=", ">>>=", "**=", "&&=", "||="
    };

    private static readonly HashSet<string> BlockKinds = new(StringComparer.Ordinal)
    {
        "if", "elseif", "else", "for", "foreach", "while", "do", "switch", "case", "def",
        "function", "class", "try", "catch", "finally", "with", "property"
    };

    public static List<ParsedStatement> Parse(string source, IReadOnlyList<CodeStatementSpan> spans,
        string? language, CodeReadingOptions options)
    {
        var result = new List<ParsedStatement>();
        var indentation = language is "python" or "bash";
        var braceDepth = 0;
        var indentStack = new List<int> { -1 };
        var pendingBlock = false;
        var lineStarts = BuildLineStarts(source);
        // Profundidad del cuerpo de una clase/interfaz/registro. Permite distinguir
        // un miembro tipado ('nombre: string') de una variable local.
        var containers = new List<int>();

        for (var spanIndex = 0; spanIndex < spans.Count; spanIndex++)
        {
            var span = spans[spanIndex];
            var indent = IndentOf(source, lineStarts, span.Line);
            var allComment = span.Tokens.Count > 0 && span.Tokens.All(t => t.Kind == CodeTokenKind.Comment);
            var codeTokens = allComment
                ? Array.Empty<CodeToken>()
                : span.Tokens.Where(t => t.Kind != CodeTokenKind.Comment).ToArray();

            if (codeTokens.Length == 0 && !allComment && span.CommentTail is null)
                continue; // llaves o separadores aislados: no generan narración

            var leadingCloses = codeTokens.TakeWhile(t => t.Is("}")).Count();
            var opens = codeTokens.Count(t => t.Is("{"));
            var closes = codeTokens.Count(t => t.Is("}"));
            var previousBraceDepth = braceDepth;
            if (!indentation)
                braceDepth = Math.Max(0, braceDepth + opens - closes);

            int depth;
            if (indentation)
            {
                var current = indentStack.Count > 1 ? indentStack[^1] : -1;
                if (pendingBlock && indent > current)
                {
                    indentStack.Add(indent);
                    pendingBlock = false;
                }
                else
                {
                    // Incluye el caso pendingBlock sin suite indentada (suite
                    // vacía o dedent inmediato): la expectativa caduca aquí en
                    // vez de quedar armada para una línea posterior cualquiera.
                    pendingBlock = false;
                    while (indentStack.Count > 1 && indent < indentStack[^1])
                        indentStack.RemoveAt(indentStack.Count - 1);
                }
                depth = indentStack.Count - 1;
            }
            else
            {
                depth = Math.Max(0, previousBraceDepth - leadingCloses);
            }

            // Un span de solo delimitadores (p. ej. la '{' de Allman en su propia
            // línea) no sale del cuerpo del tipo: sin esta guarda, el contenedor
            // de la clase se desapila antes de añadirlo y los miembros pierden
            // su condición de campos.
            var onlyDelimiters = codeTokens.Length > 0 &&
                                 codeTokens.All(t => t.Kind == CodeTokenKind.Delimiter);
            if (!onlyDelimiters)
            {
                while (containers.Count > 0 && depth < containers[^1])
                    containers.RemoveAt(containers.Count - 1);
            }
            var inTypeBody = containers.Count > 0 && depth == containers[^1];

            ParsedStatement? parsed;
            ParsedStatement? prepend = null;
            var inlineSuites = new List<ParsedStatement>();
            var inlineBodyStart = -1;
            if (span.Line == 1 && span.Text.TrimStart().StartsWith("#!", StringComparison.Ordinal))
            {
                parsed = new ParsedStatement(span.Line, span.Text, "shebang", span.Tokens,
                    Value: span.Text.Trim());
            }
            else if (allComment)
            {
                var comment = string.Join(" ", span.Tokens.Select(t => CommentText(t.Text)));
                parsed = new ParsedStatement(span.Line, span.Text, "comment", span.Tokens,
                    Value: comment);
            }
            else if (codeTokens.Length == 0)
            {
                continue;
            }
            else
            {
                // En lenguajes con llaves, '} else {' y '} while (...)' llegan con la
                // llave de cierre delante: se descarta para reconocer la construcción.
                var classifyTokens = codeTokens;
                if (!indentation)
                {
                    var skip = 0;
                    while (skip < classifyTokens.Length && classifyTokens[skip].Is("}")) skip++;
                    if (skip > 0) classifyTokens = Slice(classifyTokens, skip, classifyTokens.Length).ToArray();

                    // Un método puede cerrar su cabecera con ')' en una línea y abrir
                    // la llave en la siguiente. La llave sintética solo se usa para
                    // clasificar; la profundidad real se calcula con los tokens reales.
                    if (classifyTokens.Length > 0 && classifyTokens[^1].Is(")") &&
                        NextSpanOpensBlock(spans, spanIndex))
                    {
                        var previous = classifyTokens[^1];
                        var extended = new CodeToken[classifyTokens.Length + 1];
                        for (var k = 0; k < classifyTokens.Length; k++) extended[k] = classifyTokens[k];
                        extended[^1] = new CodeToken(CodeTokenKind.Delimiter, "{", previous.Line,
                            previous.End, previous.End);
                        classifyTokens = extended;
                    }
                }
                // Decorador/atributo seguido de declaración en la misma línea
                // ('@staticmethod def f():' o '[HttpGet] public void M()'):
                // se emiten dos instrucciones en vez de perder una de ellas.
                IReadOnlyList<CodeToken> inlineTokens = codeTokens;
                if (SplitLeadingDecorator(classifyTokens, language) is { } split &&
                    Classify(new CodeStatementSpan(span.Line, TokensText(source, split.Leading), split.Leading),
                        split.Leading, language, inTypeBody) is { } leadingParsed &&
                    Classify(span, split.Rest, language, inTypeBody) is { } restParsed)
                {
                    prepend = leadingParsed;
                    parsed = restParsed;
                    inlineTokens = split.Rest;
                }
                else
                {
                    parsed = Classify(span, classifyTokens, language, inTypeBody);
                }
                if (parsed is null) continue; // estructura puramente estructural
                parsed = parsed with { CommentTail = span.CommentTail is null ? null : CommentText(span.CommentTail) };

                // Cuerpos inline anidados ('if (a) if (b) uno();'): se extraen
                // en cadena mientras la instrucción interior sea a su vez una
                // cabecera con cuerpo en la misma línea.
                var suiteHeader = parsed;
                IReadOnlyList<CodeToken> suiteTokens = inlineTokens;
                while (true)
                {
                    ParsedStatement? suite;
                    if (indentation)
                    {
                        suite = TryInlineSuite(source, span, suiteTokens, suiteHeader, language,
                            out var bodyTokens);
                        if (suite is null) break;
                        inlineSuites.Add(suite);
                        suiteHeader = suite;
                        suiteTokens = bodyTokens;
                    }
                    else
                    {
                        suite = TryInlineBody(source, span, suiteTokens, suiteHeader, language,
                            out var bodyStart);
                        if (suite is null) break;
                        if (inlineSuites.Count == 0) inlineBodyStart = bodyStart;
                        inlineSuites.Add(suite);
                        suiteHeader = suite;
                        suiteTokens = Slice(suiteTokens, bodyStart, suiteTokens.Count);
                    }
                }
            }

            if (prepend is null && inlineSuites.Count > 1 && inlineBodyStart > 0)
            {
                // La cabecera no debe repetir el cuerpo en el modo técnico.
                var firstHeader = codeTokens[0];
                var lastHeader = codeTokens[inlineBodyStart - 1];
                if (firstHeader.Start <= lastHeader.End && lastHeader.End <= source.Length)
                    parsed = parsed with { Original = source[firstHeader.Start..lastHeader.End] };
            }
            else if (prepend is null && inlineSuites.Count == 1 && inlineBodyStart > 0)
            {
                var firstHeader = codeTokens[0];
                var lastHeader = inlineBodyStart - 1 < codeTokens.Length
                    ? codeTokens[inlineBodyStart - 1] : codeTokens[^1];
                if (firstHeader.Start <= lastHeader.End && lastHeader.End <= source.Length &&
                    lastHeader.End <= codeTokens[^1].End)
                    parsed = parsed with { Original = source[firstHeader.Start..lastHeader.End] };
            }

            parsed = parsed with { Depth = depth };
            if (prepend is not null)
                result.Add(prepend with { Depth = depth });
            result.Add(parsed);
            for (var s = 0; s < inlineSuites.Count; s++)
                result.Add(inlineSuites[s] with { Depth = depth + 1 + s });

            if (IsContainerKind(parsed.Kind) ||
                (parsed.Kind == "type" && codeTokens.Any(t => t.Is("{"))))
                containers.Add(depth + 1);

            if (indentation && BlockKinds.Contains(parsed.Kind) && span.Tokens.Count > 0 &&
                span.Tokens[span.Tokens.Count - 1].Is(":"))
                pendingBlock = true;
        }

        return result;
    }

    private sealed record LeadingSplit(IReadOnlyList<CodeToken> Leading, IReadOnlyList<CodeToken> Rest);

    /// <summary>
    /// Separa un decorador ('@app.route("/")') o atributo de C# ('[HttpGet]')
    /// inicial cuando en la misma instrucción sigue una declaración.
    /// </summary>
    private static LeadingSplit? SplitLeadingDecorator(IReadOnlyList<CodeToken> tokens, string? language)
    {
        if (tokens.Count < 2) return null;

        if (tokens[0].Is("@") && language != "css")
        {
            var i = 1;
            if (tokens[i].Kind != CodeTokenKind.Identifier) return null;
            i++;
            while (i + 1 < tokens.Count && tokens[i].Is(".") &&
                   tokens[i + 1].Kind == CodeTokenKind.Identifier)
                i += 2;
            if (i < tokens.Count && tokens[i].Is("("))
            {
                var close = Matching(tokens, i, "(", ")");
                if (close < 0) return null;
                i = close + 1;
            }
            return SplitAt(tokens, i);
        }

        if (tokens[0].Is("[") && language is "csharp" or "java" or "c" or "cpp")
        {
            var close = Matching(tokens, 0, "[", "]");
            if (close <= 1) return null;
            // Un literal de arreglo ('[1, 2, 3]') no es un atributo.
            if (tokens[1].Kind is not (CodeTokenKind.Identifier or CodeTokenKind.Keyword)) return null;
            return SplitAt(tokens, close + 1);
        }

        return null;
    }

    private static LeadingSplit? SplitAt(IReadOnlyList<CodeToken> tokens, int consumed)
    {
        if (consumed <= 0 || consumed >= tokens.Count) return null;
        var rest = Slice(tokens, consumed, tokens.Count);
        if (rest.Count == 0 || rest.All(t => t.Is(";"))) return null;
        return new LeadingSplit(Slice(tokens, 0, consumed), rest);
    }

    private static string TokensText(string source, IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count == 0) return string.Empty;
        var first = tokens[0];
        var last = tokens[^1];
        return first.Start <= last.End && last.End <= source.Length
            ? source[first.Start..last.End]
            : string.Join(" ", tokens.Select(t => t.Text));
    }

    /// <summary>
    /// En Python y Bash una estructura puede llevar su cuerpo en la misma línea después
    /// de ':' ('if activo: ejecutar()'). Esa instrucción interior se conserva como una
    /// estructura anidada en lugar de descartarse al narrar el encabezado.
    /// </summary>
    private static ParsedStatement? TryInlineSuite(string source, CodeStatementSpan span,
        IReadOnlyList<CodeToken> codeTokens, ParsedStatement header, string? language,
        out IReadOnlyList<CodeToken> bodyTokens)
    {
        bodyTokens = Array.Empty<CodeToken>();
        if (!BlockKinds.Contains(header.Kind) || codeTokens.Count == 0) return null;

        var depth = 0;
        var colon = -1;
        for (var i = 0; i < codeTokens.Count; i++)
        {
            if (codeTokens[i].Is("(") || codeTokens[i].Is("[") || codeTokens[i].Is("{")) depth++;
            else if (codeTokens[i].Is(")") || codeTokens[i].Is("]") || codeTokens[i].Is("}"))
                depth = Math.Max(0, depth - 1);
            else if (depth == 0 && codeTokens[i].Is(":")) { colon = i; break; }
        }
        if (colon <= 0 || colon >= codeTokens.Count - 1) return null;

        var inline = Slice(codeTokens, colon + 1, codeTokens.Count);
        if (inline.Count == 0 || inline.All(t => t.Kind == CodeTokenKind.Delimiter)) return null;
        bodyTokens = inline;

        var first = inline[0];
        var last = inline[^1];
        var text = last.End <= source.Length && first.Start <= last.End
            ? source[first.Start..last.End]
            : string.Join(" ", inline.Select(t => t.Text));
        return Classify(new CodeStatementSpan(span.Line, text, inline), inline, language, false);
    }

    /// <summary>
    /// En lenguajes con llaves una estructura puede llevar su cuerpo en la misma
    /// línea ('if (a) uno();'). Se extrae para no perder la instrucción interior.
    /// </summary>
    private static ParsedStatement? TryInlineBody(string source, CodeStatementSpan span,
        IReadOnlyList<CodeToken> codeTokens, ParsedStatement header, string? language,
        out int bodyStart)
    {
        bodyStart = -1;
        if (header.Kind is not ("if" or "elseif" or "while" or "for" or "foreach" or "else" or "do"))
            return null;

        var start = header.Kind is "else" or "do" ? 1 : -1;
        if (start < 0)
        {
            var open = FindIndex(codeTokens, t => t.Is("("));
            if (open < 0) return null;
            var close = Matching(codeTokens, open, "(", ")");
            if (close < 0) return null;
            start = close + 1;
        }

        if (start <= 0 || start >= codeTokens.Count) return null;
        if (codeTokens[start].Is("{")) return null;

        var body = Slice(codeTokens, start, codeTokens.Count);
        if (body.Count == 0 || body.All(t => t.Kind == CodeTokenKind.Delimiter)) return null;

        var first = body[0];
        var last = body[^1];
        var text = first.Start <= last.End && last.End <= source.Length
            ? source[first.Start..last.End]
            : string.Join(" ", body.Select(t => t.Text));
        var parsed = Classify(new CodeStatementSpan(span.Line, text, body), body, language, false);
        if (parsed is null) return null;
        bodyStart = start;
        return parsed;
    }

    private static bool IsContainerKind(string kind) =>
        kind is "class" or "interface" or "struct" or "record";

    /// <summary>Indica si la siguiente instrucción comienza con la llave de apertura del bloque.</summary>
    private static bool NextSpanOpensBlock(IReadOnlyList<CodeStatementSpan> spans, int index)
    {
        if (index + 1 >= spans.Count) return false;
        foreach (var token in spans[index + 1].Tokens)
        {
            if (token.Kind == CodeTokenKind.Comment) continue;
            return token.Is("{");
        }
        return false;
    }

    private static ParsedStatement? Classify(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language, bool inTypeBody)
    {
        // Solo se descartan líneas puramente estructurales (llaves, paréntesis,
        // separadores). Cualquier otro símbolo se conserva como contenido de reserva.
        if (tokens.Count == 0 || tokens.All(t => t.Kind == CodeTokenKind.Delimiter))
            return null;

        // Bloque PHP explícito: se analiza su contenido y se ignoran los delimitadores.
        if (language == "php")
        {
            if (tokens.All(t => t.Is("?") || t.Is(">") || t.Is(";")))
                return null; // cierre '?>' sin contenido propio

            if (tokens.Count >= 3 && tokens[0].Is("<") && tokens[1].Is("?") &&
                tokens[2].IsWord("php"))
            {
                var rest = Slice(tokens, 3, tokens.Count);
                var end = rest.Count;
                while (end > 0 && (rest[end - 1].Is("?") || rest[end - 1].Is(">") || rest[end - 1].Is(";")))
                    end--;
                rest = Slice(rest, 0, end);
                if (rest.Count == 0)
                    return new ParsedStatement(span.Line, span.Text, "php", tokens, Value: "bloque PHP");
                var inner = Classify(span, rest, language, inTypeBody);
                if (inner is not null) return inner;
            }
        }

        // Atributos y decoradores en una línea propia. En CSS '@' abre una
        // at-rule (@media, @import, @keyframes): no es un decorador.
        if (language != "css" && tokens[0].Is("@") && TryDecorator(span, tokens) is { } decorator)
            return decorator;
        if (tokens[0].Is("[") && TryAttribute(span, tokens, language) is { } attribute)
            return attribute;

        // Preprocesador C/C++: '#include' se trata como importación y el resto se
        // conserva como directiva, sin inventar una estructura del lenguaje.
        if (tokens[0].Is("#") && tokens.Count > 1)
        {
            if (tokens[1].IsWord("include") && TryImport(tokens, out var included))
                return new ParsedStatement(span.Line, span.Text, "import", tokens, Value: included);
            return TryPreprocessor(span, tokens);
        }

        // Importaciones y directivas.
        if (TryImport(tokens, out var module))
            return new ParsedStatement(span.Line, span.Text, "import", tokens, Value: module);

        // Espacios de nombres.
        if (tokens[0].IsWord("namespace") && tokens.Count > 1)
        {
            var namespaceName = Join(Slice(tokens, 1, tokens.Count)).TrimEnd('{').Trim();
            if (namespaceName.Length > 0)
                return new ParsedStatement(span.Line, span.Text, "namespace", tokens,
                    Name: namespaceName);
        }

        // Clases, interfaces, estructuras y enumeraciones.
        if (TryClass(tokens, out var classKind, out var className, out var classBases))
            return new ParsedStatement(span.Line, span.Text, classKind, tokens, Name: className,
                TypeName: classKind, BaseList: classBases);

        var first = tokens[0];

        // Condicionales (incluido 'else if': se comprueba antes que el 'else' simple).
        if (first.IsWord("if") || first.IsWord("elif") ||
            (first.IsWord("else") && tokens.Count > 1 && tokens[1].IsWord("if")))
        {
            var kind = first.IsWord("elif") || (first.IsWord("else") && tokens.Count > 1 && tokens[1].IsWord("if"))
                ? "elseif" : "if";
            // 'elif' es UN token (la condición empieza en 1); 'else if' son dos.
            // Con 2 fijo, el primer identificador de la condición de un elif
            // se perdía ('elif a == 0' se oía «si igual a 0»).
            var conditionStart = first.IsWord("else") ? 2 : 1;
            var condition = ConditionTokens(tokens, conditionStart);
            return new ParsedStatement(span.Line, span.Text, kind, tokens, ValueTokens: condition);
        }

        if (first.IsWord("else"))
            return new ParsedStatement(span.Line, span.Text, "else", tokens);

        // Bucles. 'foreach' se comprueba antes que una posible función: sin esto
        // 'foreach (var x in xs)' parecía una función llamada foreach.
        if (first.IsWord("foreach"))
            return ClassifyForEach(span, tokens);
        if (first.IsWord("for"))
        {
            if (tokens.Count > 1 && tokens[1].Is("("))
            {
                var close = Matching(tokens, 1, "(", ")");
                if (close > 1)
                {
                    var inside = Slice(tokens, 2, close);
                    var separator = inside.FirstOrDefault(t => t.Is(";"));
                    if (separator is not null)
                    {
                        var parts = SplitParts(inside, ";").Take(3).ToArray();
                        return new ParsedStatement(span.Line, span.Text, "for", tokens,
                            Parts: parts.Select(p => JoinSpaced(p)).ToArray(),
                            PartTokens: parts);
                    }
                    var ofIndex = FindIndex(inside, t => t.IsWord("of") || t.IsWord("in"));
                    if (ofIndex >= 0)
                    {
                        var name = LastIdentifier(Slice(inside, 0, ofIndex));
                        return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                            Name: name, ValueTokens: Slice(inside, ofIndex + 1, inside.Count));
                    }
                }
            }
            var inIndex = FindIndex(tokens, t => t.IsWord("in"));
            if (inIndex > 1)
                return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                    Name: LastIdentifier(Slice(tokens, 1, inIndex)),
                    ValueTokens: Slice(tokens, inIndex + 1, tokens.Count).TakeWhile(t => !t.Is(":")).ToArray());
        }

        if (first.IsWord("while"))
            return new ParsedStatement(span.Line, span.Text, "while", tokens,
                ValueTokens: ConditionTokens(tokens, 1));

        if (first.IsWord("do"))
            return new ParsedStatement(span.Line, span.Text, "do", tokens);

        if (first.IsWord("with"))
        {
            // 'WITH cte AS (...) SELECT ...' es SQL (CTE), no el 'with' de Python:
            // la evidencia SQL ('as' seguido de '(' o una sentencia directa) manda.
            // Se comprueba aquí porque esta rama va antes que TrySql.
            var asIndex = FindIndex(tokens, t => t.IsWord("as"));
            var isCte = asIndex > 1 && asIndex + 1 < tokens.Count && tokens[asIndex + 1].Is("(");
            var directSql = tokens.Count > 1 && SqlStarters.Contains(tokens[1].Text);
            if (isCte || directSql)
                return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                    SqlText: span.Text.Trim().TrimEnd(';'));
            return new ParsedStatement(span.Line, span.Text, "with", tokens,
                ValueTokens: ConditionTokens(tokens, 1));
        }

        if (language == "bash" && (first.IsWord("fi") || first.IsWord("done")))
            return new ParsedStatement(span.Line, span.Text, "end", tokens);

        // Excepciones.
        if (first.IsWord("try"))
            return new ParsedStatement(span.Line, span.Text, "try", tokens);
        if (first.IsWord("catch") || first.IsWord("except"))
            return new ParsedStatement(span.Line, span.Text, "catch", tokens,
                ValueTokens: Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is("{") && !t.Is(":")).ToArray());
        if (first.IsWord("finally"))
            return new ParsedStatement(span.Line, span.Text, "finally", tokens);
        if (first.IsWord("throw") || first.IsWord("raise"))
            return new ParsedStatement(span.Line, span.Text, "throw", tokens,
                ValueTokens: Slice(tokens, 1, tokens.Count));

        // Retornos.
        if (first.IsWord("return") || first.IsWord("yield"))
            return new ParsedStatement(span.Line, span.Text, "return", tokens,
                ValueTokens: Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is(";")).ToArray());

        // Switch / case.
        if (first.IsWord("switch"))
            return new ParsedStatement(span.Line, span.Text, "switch", tokens,
                ValueTokens: ConditionTokens(tokens, 1));
        if (first.IsWord("case"))
            return new ParsedStatement(span.Line, span.Text, "case", tokens,
                ValueTokens: Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is(":")).ToArray());
        if (first.IsWord("default") && tokens.Count > 1 && tokens[1].Is(":"))
            return new ParsedStatement(span.Line, span.Text, "case", tokens);

        // Saltos de control.
        if (first.IsWord("break") || first.IsWord("continue") || first.IsWord("pass"))
            return new ParsedStatement(span.Line, span.Text, "jump", tokens, Name: first.Text);

        // Tipo de TypeScript: 'type Usuario = { ... }'.
        if (language == "typescript" && first.IsWord("type") && tokens.Count > 1 &&
            tokens[1].Kind == CodeTokenKind.Identifier)
        {
            var assign = FindIndex(tokens, t => t.Is("="));
            var valueTokens = assign > 0
                ? Slice(tokens, assign + 1, tokens.Count).TakeWhile(t => !t.Is(";")).ToArray()
                : null;
            return new ParsedStatement(span.Line, span.Text, "type", tokens,
                Name: tokens[1].Text, ValueTokens: valueTokens);
        }

        if (TrySql(span, tokens, language) is { } sql)
            return sql;

        if (TryDoctype(span, tokens) is { } doctype)
            return doctype;

        if (TryHtml(span, tokens, language) is { } html)
            return html;

        if (TryCss(span, tokens, language) is { } css)
            return css;

        // JSON: se conserva cada par clave/valor del objeto o arreglo.
        if (language == "json")
            return new ParsedStatement(span.Line, span.Text, "json", tokens);

        // Propiedades (C#, TypeScript) antes que funciones: 'int Edad => _edad'
        // es un miembro con cuerpo de expresión, no una función.
        if (TryProperty(span, tokens, language, inTypeBody) is { } property)
            return property;

        if (TryFunction(tokens, language, inTypeBody, out var functionName, out var parameters,
                out var returnType, out var bodyTokens))
            return new ParsedStatement(span.Line, span.Text, "function", tokens, Name: functionName,
                Parameters: parameters, TypeName: returnType, ValueTokens: bodyTokens);

        if (TryAssignment(span, tokens, inTypeBody) is { } assignment)
            return assignment;

        if (TryIncrement(span, tokens) is { } increment)
            return increment;

        if (TryDeclaration(span, tokens, language, inTypeBody) is { } declaration)
            return declaration;

        // Una espera de promesa conserva la llamada y su intención.
        if (first.IsWord("await") && tokens.Count > 1)
        {
            var awaited = Slice(tokens, 1, tokens.Count);
            if (TryCall(awaited, out var awaitedName, out var awaitedArgs))
                return new ParsedStatement(span.Line, span.Text, "await", tokens,
                    Name: awaitedName, ValueTokens: awaitedArgs);
            return new ParsedStatement(span.Line, span.Text, "await", tokens,
                ValueTokens: awaited);
        }

        // Creación de instancias sin asignación: 'new Persona("Ana");'.
        if (first.IsWord("new") && tokens.Count > 1)
        {
            var created = Slice(tokens, 1, tokens.Count);
            if (TryCall(created, out var createdName, out var createdArgs))
                return new ParsedStatement(span.Line, span.Text, "new", tokens,
                    Name: createdName, ValueTokens: createdArgs);
            // Instanciación genérica sin paréntesis: 'new List<int> { 1, 2 }'.
            // Los argumentos de tipo se retiran para no oírlos como «menor que».
            var genericOpen = FindIndex(created, t => t.Is("<"));
            if (genericOpen > 0)
            {
                var genericClose = Matching(created, genericOpen, "<", ">");
                if (genericClose > genericOpen &&
                    created.Take(genericOpen).All(t =>
                        t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword || t.Is(".") || t.Is("::")))
                {
                    return new ParsedStatement(span.Line, span.Text, "new", tokens,
                        Name: Join(Slice(created, 0, genericOpen)),
                        ValueTokens: Slice(created, genericClose + 1, created.Count));
                }
            }
            return new ParsedStatement(span.Line, span.Text, "new", tokens,
                ValueTokens: created);
        }

        if (TryCall(tokens, out var callName, out var args))
            return new ParsedStatement(span.Line, span.Text, "call", tokens,
                Name: callName, ValueTokens: args);

        // Comandos de shell sin paréntesis: 'echo "hola"', 'set -e', 'cd /ruta'.
        if (language == "bash" && first.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword)
            return new ParsedStatement(span.Line, span.Text, "call", tokens,
                Name: first.Text, ValueTokens: Slice(tokens, 1, tokens.Count));

        // Comandos PHP habituales que no usan paréntesis.
        if (language == "php" && first.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            (first.IsWord("echo") || first.IsWord("print")))
            return new ParsedStatement(span.Line, span.Text, "call", tokens,
                Name: first.Text, ValueTokens: Slice(tokens, 1, tokens.Count));

        // Docstring de Python y demás literales sueltos: su contenido es texto
        // para leer, no una instrucción «Código: …» sin interpretar.
        if (tokens.Count == 1 && tokens[0].Kind == CodeTokenKind.String)
        {
            var content = StandaloneStringContent(tokens[0].Text);
            if (content.Length > 0)
                return new ParsedStatement(span.Line, span.Text, "text", tokens, Value: content);
        }

        // Reserva: se conserva el contenido original sin inventar una estructura.
        return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);
    }

    /// <summary>Contenido de un literal suelto, sin prefijos ni comillas.</summary>
    private static string StandaloneStringContent(string tokenText)
    {
        var i = 0;
        while (i < tokenText.Length && "rRbBuUfF$@".IndexOf(tokenText[i]) >= 0)
            i++;
        if (i >= tokenText.Length)
            return string.Empty;
        var quote = tokenText[i];
        var run = 1;
        while (i + run < tokenText.Length && tokenText[i + run] == quote && run < 3)
            run++;
        var content = tokenText[(i + run)..];
        var closing = new string(quote, run);
        if (content.EndsWith(closing, StringComparison.Ordinal))
            content = content[..^run];
        return content.Trim();
    }

    /// <summary>
    /// Reconoce sentencias SQL. 'WITH' solo inicia SQL cuando va seguido de otra
    /// sentencia SQL (WITH cte AS (...)); en Python abre un bloque.
    /// </summary>
    private static ParsedStatement? TrySql(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        var first = tokens[0];
        if (first.IsWord("with"))
        {
            var asIndex = FindIndex(tokens, t => t.IsWord("as"));
            var cte = asIndex > 1 && asIndex + 1 < tokens.Count && tokens[asIndex + 1].Is("(");
            var directSql = tokens.Count > 1 && SqlStarters.Contains(tokens[1].Text);
            if (cte || directSql)
                return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                    SqlText: span.Text.Trim().TrimEnd(';'));
        }

        if ((first.Kind is CodeTokenKind.Keyword or CodeTokenKind.Identifier) &&
            SqlStarters.Contains(first.Text))
        {
            // Fuera de un documento SQL, una llamada o asignación que empieza por una
            // palabra como 'update' no es una sentencia. Se exige evidencia SQL real.
            if (language != "sql" && !HasSqlEvidence(tokens))
                return null;
            return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                SqlText: span.Text.Trim().TrimEnd(';'));
        }

        return null;
    }

    private static bool HasSqlEvidence(IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count < 3) return false;
        if (tokens[1].Is("(") || tokens[1].Is(".") || tokens[1].Is("=")) return false;

        foreach (var token in tokens)
        {
            if (token.IsWord("from") || token.IsWord("into") || token.IsWord("where") ||
                token.IsWord("set") || token.IsWord("values") || token.IsWord("table") ||
                token.IsWord("join") || token.IsWord("order") || token.IsWord("group") ||
                token.IsWord("having") || token.IsWord("distinct"))
                return true;
        }

        // 'SELECT nombre' en mayúsculas es una convención SQL habitual; una palabra
        // suelta en minúsculas no basta.
        return tokens[0].Text.Length > 1 &&
               tokens[0].Text.Equals(tokens[0].Text.ToUpperInvariant(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Etiquetas HTML/XML con atributos, contenido en la misma línea y cierre. También
    /// reconoce pares clave/valor de documentos HTML/XML.
    /// </summary>
    private static ParsedStatement? TryHtml(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        var first = tokens[0];
        if (first.Is("<") && tokens.Count > 1 &&
            (tokens[1].Kind == CodeTokenKind.Identifier || (tokens[1].Is("/") && tokens.Count > 2)))
        {
            var closing = tokens[1].Is("/");
            var tagIndex = closing ? 2 : 1;
            var tag = tokens[tagIndex].Text;
            var closeAngle = FindIndex(tokens, tagIndex + 1, t => t.Is(">"));
            var selfClosing = closeAngle > tagIndex + 1 && tokens[closeAngle - 1].Is("/");
            string? attributes = null;
            if (closeAngle > tagIndex + 1)
            {
                var attributesEnd = selfClosing ? closeAngle - 1 : closeAngle;
                attributes = TextBetween(span, tokens[tagIndex], tokens[attributesEnd])
                    .Trim().TrimEnd('/').Trim();
            }

            string? content = null;
            var hasClosingTag = false;
            if (!closing && closeAngle > 0)
            {
                // Todo el texto hasta el cierre de ESTA etiqueta, incluidos los
                // tramos tras etiquetas anidadas («<p>Hola <b>mundo</b></p>» se
                // oye completo, no solo hasta el primer '<'). Sin cierre se
                // conserva el resto del span en vez de perderlo.
                var parts = new List<string>();
                var cursor = closeAngle;
                while (cursor >= 0)
                {
                    var nextOpen = FindIndex(tokens, cursor + 1, t => t.Is("<"));
                    var runEnd = nextOpen < 0 ? tokens.Count : nextOpen;
                    if (runEnd > cursor + 1)
                    {
                        var run = (nextOpen < 0
                                ? span.Text[Math.Clamp(tokens[cursor].End - tokens[0].Start, 0, span.Text.Length)..]
                                : TextBetween(span, tokens[cursor], tokens[nextOpen])).Trim();
                        if (run.Length > 0)
                            parts.Add(run);
                    }
                    if (nextOpen < 0)
                        break;
                    if (nextOpen + 2 < tokens.Count && tokens[nextOpen + 1].Is("/") &&
                        tokens[nextOpen + 2].Text.Equals(tag, StringComparison.OrdinalIgnoreCase))
                    {
                        hasClosingTag = true;
                        break;
                    }
                    cursor = FindIndex(tokens, nextOpen + 1, t => t.Is(">"));
                }
                if (parts.Count > 0)
                    content = string.Join(" ", parts);
            }

            return new ParsedStatement(span.Line, span.Text, "html", tokens, Tag: tag,
                IsClosingTag: closing, Attributes: NullIfEmpty(attributes), Content: NullIfEmpty(content),
                HasClosingTag: hasClosingTag, SelfClosing: selfClosing);
        }

        // Texto suelto entre etiquetas: se lee como contenido, no como código.
        if (language is "html" or "xml" && !tokens.Any(t => t.Is("<")))
        {
            var text = span.Text.Trim();
            if (text.Length > 0)
                return new ParsedStatement(span.Line, span.Text, "text", tokens, Value: text);
        }

        return null;
    }

    /// <summary>Hojas de estilo: at-rules, selectores y declaraciones.</summary>
    private static ParsedStatement? TryCss(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        if (language != "css")
            return null;

        var first = tokens[0];
        if (first.Is("@") && tokens.Count > 1)
            return new ParsedStatement(span.Line, span.Text, "at-rule", tokens,
                Name: tokens[1].Text,
                Value: Join(Slice(tokens, 2, tokens.Count)).TrimEnd('{').Trim());
        var openBrace = FindIndex(tokens, t => t.Is("{"));
        if (openBrace > 0)
            return new ParsedStatement(span.Line, span.Text, "selector", tokens,
                Name: span.Text[..Math.Max(0, tokens[openBrace].Start - tokens[0].Start)].Trim());
        var cssColon = FindIndex(tokens, t => t.Is(":"));
        if (cssColon > 0)
            // Kind propio: reusar "property" hacía narrar las declaraciones
            // CSS como miembros de código («Propiedad color, que devuelve…»).
            return new ParsedStatement(span.Line, span.Text, "css-declaration", tokens,
                Name: Join(Slice(tokens, 0, cssColon)).Trim(),
                ValueTokens: Slice(tokens, cssColon + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(";") && !t.Is(",")).ToArray());

        return null;
    }

    /// <summary>Bucles 'foreach' con o sin paréntesis.</summary>
    private static ParsedStatement? ClassifyForEach(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        var open = FindIndex(tokens, t => t.Is("("));
        if (open >= 0)
        {
            var close = Matching(tokens, open, "(", ")");
            if (close > open)
            {
                var inside = Slice(tokens, open + 1, close);
                var inIndex = FindIndex(inside, t => t.IsWord("in"));
                if (inIndex > 0)
                {
                    return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                        Name: LastIdentifier(Slice(inside, 0, inIndex)),
                        ValueTokens: Slice(inside, inIndex + 1, inside.Count));
                }
            }
        }

        var fallback = FindIndex(tokens, t => t.IsWord("in"));
        if (fallback > 1)
        {
            return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                Name: LastIdentifier(Slice(tokens, 1, fallback)),
                ValueTokens: Slice(tokens, fallback + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(":")).ToArray());
        }

        return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);
    }

    /// <summary>Decoradores: '@app.route("/")' o '@staticmethod'.</summary>
    private static ParsedStatement? TryDecorator(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (!tokens[0].Is("@") || tokens.Count < 2) return null;

        var open = FindIndex(tokens, 1, t => t.Is("("));
        var end = open > 0 ? open : tokens.Count;
        var name = Join(Slice(tokens, 1, end));
        if (name.Length == 0) return null;

        IReadOnlyList<CodeToken>? args = null;
        if (open > 0)
        {
            var close = Matching(tokens, open, "(", ")");
            if (close > open) args = Slice(tokens, open + 1, close);
        }

        return new ParsedStatement(span.Line, span.Text, "decorator", tokens, Name: name,
            ValueTokens: args);
    }

    /// <summary>Atributos de C#/Java/C++: '[HttpGet]' o '[Route("api")]'.</summary>
    private static ParsedStatement? TryAttribute(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language)
    {
        if (language is not ("csharp" or "java" or "c" or "cpp")) return null;
        if (!tokens[0].Is("[")) return null;

        var close = Matching(tokens, 0, "[", "]");
        if (close < 0) return null;

        var rest = Slice(tokens, close + 1, tokens.Count);
        if (rest.Any(t => !t.Is(";"))) return null;

        var inside = Slice(tokens, 1, close);
        if (inside.Count == 0) return null;

        var open = FindIndex(inside, t => t.Is("("));
        var end = open > 0 ? open : inside.Count;
        var name = Join(Slice(inside, 0, end));
        if (name.Length == 0) return null;

        IReadOnlyList<CodeToken>? args = null;
        if (open > 0)
        {
            var argsClose = Matching(inside, open, "(", ")");
            if (argsClose > open) args = Slice(inside, open + 1, argsClose);
        }

        return new ParsedStatement(span.Line, span.Text, "attribute", tokens, Name: name,
            ValueTokens: args);
    }

    /// <summary>Directivas de preprocesador que no son importaciones ('#define', '#pragma').</summary>
    private static ParsedStatement? TryPreprocessor(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (!tokens[0].Is("#") || tokens.Count < 2) return null;
        return new ParsedStatement(span.Line, span.Text, "preprocessor", tokens,
            Name: tokens[1].Text, ValueTokens: Slice(tokens, 2, tokens.Count));
    }

    /// <summary>Declaración de tipo de documento o de documento XML.</summary>
    private static ParsedStatement? TryDoctype(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count < 3 || !tokens[0].Is("<")) return null;
        if (!tokens[1].Is("!") && !tokens[1].Is("?")) return null;
        if (!tokens[2].IsWord("doctype") && !tokens[2].IsWord("xml")) return null;

        var end = FindIndex(tokens, 3, t => t.Is(">"));
        var valueTokens = Slice(tokens, 3, end < 0 ? tokens.Count : end);
        return new ParsedStatement(span.Line, span.Text, "doctype", tokens,
            Name: tokens[2].Text, ValueTokens: valueTokens);
    }

    /// <summary>
    /// Propiedades y miembros tipados: 'public string Nombre { get; set; }',
    /// 'public int Edad => _edad;', 'nombre: string;' y 'edad?: number'.
    /// </summary>
    private static ParsedStatement? TryProperty(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody)
    {
        // Miembros tipados de una interfaz o clase TypeScript/Python.
        if (inTypeBody && language is "typescript" or "javascript" or "python")
        {
            var start = SkipPrefix(tokens, 0);
            var colon = FindIndex(tokens, start, t => t.Is(":"));
            if (colon > start &&
                FindIndex(tokens, start, t => AssignmentOperators.Contains(t.Text)) < 0 &&
                FindIndex(tokens, start, t => t.Is("(")) < 0)
            {
                var nameIndex = colon - 1;
                var optional = nameIndex >= start && tokens[nameIndex].Is("?");
                if (optional) nameIndex--;
                if (nameIndex >= start && tokens[nameIndex].Kind == CodeTokenKind.Identifier)
                {
                    var typeTokens = Slice(tokens, colon + 1, tokens.Count)
                        .TakeWhile(t => !t.Is(";") && !t.Is(",")).ToArray();
                    if (typeTokens.Length > 0 && TypeLike(typeTokens))
                    {
                        return new ParsedStatement(span.Line, span.Text, "property", tokens,
                            Name: tokens[nameIndex].Text, TypeName: TypeText(typeTokens),
                            IsOptional: optional);
                    }
                }
            }
        }

        // Propiedad con llaves de acceso: '{ get; set; }'.
        if (language is "csharp" or "typescript")
        {
            var openBrace = FindIndex(tokens, t => t.Is("{"));
            if (openBrace > 0)
            {
                var closeBrace = FindLastIndex(tokens, tokens.Count, t => t.Is("}"));
                if (closeBrace > openBrace)
                {
                    var accessors = new List<string>();
                    for (var i = openBrace + 1; i < closeBrace; i++)
                    {
                        if (!tokens[i].IsWord("get") && !tokens[i].IsWord("set") &&
                            !tokens[i].IsWord("init") && !tokens[i].IsWord("add") &&
                            !tokens[i].IsWord("remove")) continue;
                        var accessor = tokens[i].Text.ToLowerInvariant();
                        if (!accessors.Contains(accessor)) accessors.Add(accessor);
                    }

                    var assign = FindIndex(tokens,
                        t => t.Kind == CodeTokenKind.Operator && AssignmentOperators.Contains(t.Text));
                    if (accessors.Count > 0 && (assign < 0 || assign > closeBrace))
                    {
                        var nameIndex = FindLastIndex(tokens, openBrace,
                            t => t.Kind == CodeTokenKind.Identifier);
                        if (nameIndex > 0)
                        {
                            var typeStart = SkipPrefix(tokens, 0);
                            var typeTokens = Slice(tokens, typeStart, nameIndex);
                            if (TypeLike(typeTokens))
                            {
                                return new ParsedStatement(span.Line, span.Text, "property", tokens,
                                    Name: tokens[nameIndex].Text, TypeName: TypeText(typeTokens),
                                    Accessors: string.Join(",", accessors),
                                    ValueTokens: assign > closeBrace
                                        ? Slice(tokens, assign + 1, tokens.Count)
                                            .TakeWhile(t => !t.Is(";")).ToArray()
                                        : null);
                            }
                        }
                    }
                }
            }
        }

        // Propiedad con cuerpo de expresión: 'int Edad => _edad;'. No debe confundirse
        // con un método ('int F(int x) => ...') ni con una flecha asignada ('= x => ...').
        var arrow = FindIndex(tokens, t => t.Is("=>"));
        // Un '(' en el cuerpo ('int Total => Sumar(a, b)') no invalida la
        // propiedad; solo uno antes de la flecha indicaría parámetros de método.
        if (arrow > 1 && FindIndex(tokens.Take(arrow).ToArray(), t => t.Is("(")) < 0 &&
            FindIndex(tokens, t => t.Is("=")) < 0)
        {
            var nameIndex = arrow - 1;
            if (tokens[nameIndex].Kind == CodeTokenKind.Identifier)
            {
                var typeStart = SkipPrefix(tokens, 0);
                var typeTokens = Slice(tokens, typeStart, nameIndex);
                if (TypeLike(typeTokens))
                {
                    return new ParsedStatement(span.Line, span.Text, "property", tokens,
                        Name: tokens[nameIndex].Text, TypeName: TypeText(typeTokens),
                        Accessors: "get",
                        ValueTokens: Slice(tokens, arrow + 1, tokens.Count)
                            .TakeWhile(t => !t.Is(";")).ToArray());
                }
            }
        }

        return null;
    }

    private static int SkipModifiers(IReadOnlyList<CodeToken> tokens, int start)
    {
        while (start < tokens.Count && tokens[start].Kind == CodeTokenKind.Keyword &&
               ModifierWords.Contains(tokens[start].Text))
            start++;
        return start;
    }

    /// <summary>Salta atributos iniciales y modificadores: '[Required] public string'.</summary>
    private static int SkipPrefix(IReadOnlyList<CodeToken> tokens, int start)
    {
        var current = SkipModifiers(tokens, start);
        while (current < tokens.Count && tokens[current].Is("["))
        {
            var close = Matching(tokens, current, "[", "]");
            if (close < 0) break;
            current = SkipModifiers(tokens, close + 1);
        }
        return current;
    }

    /// <summary>Tipos formados solo por nombres, genéricos, punteros, arreglos y uniones.</summary>
    private static bool TypeLike(IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count == 0) return false;
        var hasName = false;
        foreach (var token in tokens)
        {
            if (token.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword)
            {
                hasName = true;
                continue;
            }
            if (token.Is("<") || token.Is(">") || token.Is("[") || token.Is("]") ||
                token.Is(",") || token.Is("*") || token.Is("&") || token.Is("?") ||
                token.Is(".") || token.Is("::") || token.Is("|"))
                continue;
            return false;
        }
        return hasName;
    }

    /// <summary>Reconstruye un tipo sin separar genéricos ni calificadores.</summary>
    private static string TypeText(IReadOnlyList<CodeToken> tokens)
    {
        var sb = new StringBuilder(tokens.Count * 4);
        foreach (var token in tokens)
        {
            var tight = token.Is("<") || token.Is(">") || token.Is("[") || token.Is("]") ||
                        token.Is(".") || token.Is(",") || token.Is("?") || token.Is("::") ||
                        token.Is("*") || token.Is("&");
            if (sb.Length > 0 && !tight && sb[^1] != '<' && sb[^1] != '[' && sb[^1] != '?' &&
                sb[^1] != ':' && sb[^1] != '.')
                sb.Append(' ');
            sb.Append(token.Text);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Nombre de la función inmediatamente anterior a su lista de parámetros.</summary>
    private static int NameBeforeParen(IReadOnlyList<CodeToken> tokens, int open)
    {
        var i = open - 1;
        if (i < 0) return -1;
        if (!tokens[i].Is(">") && !tokens[i].Is(">>")) return i;

        // Método genérico: 'Obtener<T>(...)'. Se retrocede sobre el parámetro de tipo.
        // '>>' (cierre de dos genéricos anidados) cuenta como dos '>'.
        var depth = 0;
        for (; i >= 0; i--)
        {
            if (tokens[i].Is(">")) depth++;
            else if (tokens[i].Is(">>")) depth += 2;
            else if (tokens[i].Is("<<"))
            {
                depth = Math.Max(0, depth - 2);
                if (depth == 0) break;
            }
            else if (tokens[i].Is("<"))
            {
                depth--;
                if (depth == 0) break;
            }
        }
        return i > 0 ? i - 1 : -1;
    }

    /// <summary>Primer paréntesis que no pertenece a un tipo genérico.</summary>
    private static int FirstParameterParen(IReadOnlyList<CodeToken> tokens)
    {
        var angle = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("<")) angle++;
            else if (tokens[i].Is("<<")) angle += 2;
            else if (tokens[i].Is(">")) angle = Math.Max(0, angle - 1);
            else if (tokens[i].Is(">>")) angle = Math.Max(0, angle - 2);
            else if (tokens[i].Is("(") && angle == 0) return i;
        }
        return -1;
    }

    /// <summary>Profundidad de paréntesis/corchetes/llaves en una posición.</summary>
    private static int DepthAt(IReadOnlyList<CodeToken> tokens, int index)
    {
        var depth = 0;
        for (var i = 0; i < index && i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("[") || tokens[i].Is("{")) depth++;
            else if (tokens[i].Is(")") || tokens[i].Is("]") || tokens[i].Is("}"))
                depth = Math.Max(0, depth - 1);
        }
        return depth;
    }

    /// <summary>Cuerpo de una flecha o de un método con expresión, sin el ';' final.</summary>
    private static IReadOnlyList<CodeToken> BodyAfter(IReadOnlyList<CodeToken> tokens, int start)
    {
        if (start < 0 || start >= tokens.Count || tokens[start].Is("{"))
            return Array.Empty<CodeToken>();

        var body = new List<CodeToken>();
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].Is(";") || tokens[i].Is("}")) break;
            body.Add(tokens[i]);
        }
        return body;
    }

    /// <summary>Tipo de retorno de 'def'/'function' declarado con '->' o ':' (TS).</summary>
    private static string? FunctionReturnTypeAfter(IReadOnlyList<CodeToken> tokens, int start,
        string? language)
    {
        if (start >= tokens.Count) return null;

        var arrow = tokens[start].Is("->");
        var typed = language == "typescript" && tokens[start].Is(":");
        if (!arrow && !typed) return null;

        var end = FindIndex(tokens, start + 1, t => t.Is("{") || t.Is(";") || t.Is("=>") || t.Is(":"));
        var typeTokens = Slice(tokens, start + 1, end < 0 ? tokens.Count : end);
        return TypeLike(typeTokens) ? TypeText(typeTokens) : null;
    }

    /// <summary>Declaraciones de variables y asignaciones.</summary>
    /// <summary>Coma de nivel superior (fuera de (), [] y &lt;&gt;) en un fragmento.</summary>
    private static bool HasTopLevelComma(IReadOnlyList<CodeToken> tokens)
    {
        var paren = 0;
        var angle = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Is("(") || t.Is("[") || t.Is("{")) paren++;
            else if (t.Is(")") || t.Is("]") || t.Is("}")) paren = Math.Max(0, paren - 1);
            else if (t.Is("<")) angle++;
            else if (t.Is(">")) angle = Math.Max(0, angle - 1);
            else if (t.Is(">>")) angle = Math.Max(0, angle - 2);
            else if (paren == 0 && angle == 0 && t.Is(",")) return true;
        }
        return false;
    }

    private static ParsedStatement? TryAssignment(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, bool inTypeBody)
    {
        // Solo una asignación de nivel superior: 'foo(x = 5)' no asigna 'foo(x'.
        var assignIndex = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == CodeTokenKind.Operator &&
                AssignmentOperators.Contains(tokens[i].Text) && DepthAt(tokens, i) == 0)
            {
                assignIndex = i;
                break;
            }
        }
        if (assignIndex <= 0)
            return null;

        var left = Slice(tokens, 0, assignIndex);
        var right = Slice(tokens, assignIndex + 1, tokens.Count);
        var op = tokens[assignIndex].Text;

        // Asignación múltiple ('a, b = 1, 2') o declaradores ('int a, b = 2'):
        // narrarlos como variable única inventaría un tipo. Reserva literal.
        if (HasTopLevelComma(left))
            return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);

        if (TryVariable(left, out var name, out var typeName, out var valueStart))
            return new ParsedStatement(span.Line, span.Text, inTypeBody ? "field" : "variable", tokens,
                Name: name, TypeName: typeName, ValueTokens: Slice(right, valueStart, right.Count));

        return new ParsedStatement(span.Line, span.Text, "assignment", tokens,
            Target: Join(left), Operator: op, ValueTokens: right);
    }

    private static string TextBetween(CodeStatementSpan span, CodeToken from, CodeToken to)
    {
        var start = Math.Clamp(from.End - span.Tokens[0].Start, 0, span.Text.Length);
        var end = Math.Clamp(to.Start - span.Tokens[0].Start, start, span.Text.Length);
        return span.Text[start..end];
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool TryImport(IReadOnlyList<CodeToken> tokens, out string module)
    {
        module = string.Empty;
        if (tokens.Count < 2) return false;

        var start = 0;
        if (tokens[0].Is("#") && tokens.Count > 1 && tokens[1].IsWord("include")) start = 1;
        if (start >= tokens.Count || !ImportWords.Contains(tokens[start].Text)) return false;

        // 'using (recurso)' y 'using var x' no son importaciones de C#.
        if (tokens[start].IsWord("using") && start + 1 < tokens.Count &&
            (tokens[start + 1].Is("(") || tokens[start + 1].IsWord("var") ||
             tokens[start + 1].IsWord("await")))
            return false;

        // Con espacios entre tokens y sin espacios alrededor de '.': la
        // concatenación directa pegaba palabras ('abcimportOrderedDict').
        module = System.Text.RegularExpressions.Regex.Replace(
            JoinSpaced(Slice(tokens, start + 1, tokens.Count)), @"\s*\.\s*", ".")
            .Replace("< ", "<").Replace(" >", ">")
            .Trim().TrimEnd(';').Trim();
        return module.Length > 0;
    }

    private static bool TryClass(IReadOnlyList<CodeToken> tokens, out string kind, out string name,
        out string? bases)
    {
        kind = string.Empty;
        name = string.Empty;
        bases = null;
        var index = FindIndex(tokens, t => t.IsWord("class") || t.IsWord("interface") ||
            t.IsWord("struct") || t.IsWord("enum") || t.IsWord("record"));
        if (index < 0 || index + 1 >= tokens.Count) return false;
        if (tokens[index + 1].Kind != CodeTokenKind.Identifier) return false;
        kind = tokens[index].Text.ToLowerInvariant() switch
        {
            "interface" => "interface",
            "struct" => "struct",
            "enum" => "enum",
            "record" => "record",
            _ => "class"
        };
        name = tokens[index + 1].Text;

        // Bases tras el nombre hasta '{', ':' de Python o ';': en C# la lista
        // se introduce con ':' ('class Foo : Bar, IBaz'); en Python va entre
        // paréntesis ('class Foo(Base):'). Se conservan los nombres, sin
        // inventar relaciones más allá de la herencia declarada.
        var end = tokens.Count;
        var paren = 0;
        for (var i = index + 2; i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("<")) paren++;
            else if (tokens[i].Is(")") || tokens[i].Is(">")) paren = Math.Max(0, paren - 1);
            else if (paren == 0 && (tokens[i].Is("{") || tokens[i].Is(";") ||
                     (tokens[i].Is(":") && bases is null && i > index + 2 && tokens[i - 1].Is(")")) ||
                     tokens[i].IsWord("where")))
            {
                end = i;
                break;
            }
        }
        var baseTokens = Slice(tokens, index + 2, end)
            .Where(t => !t.Is(":") && !t.Is("(") && !t.Is(")"))
            .ToArray();
        if (baseTokens.Length > 0)
        {
            var text = JoinSpaced(baseTokens)
                .Replace(" <", "<").Replace("> ", ">").Replace(" ,", ",").Trim();
            if (text.Length > 0) bases = text;
        }
        return true;
    }

    private static bool TryFunction(IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody,
        out string name, out IReadOnlyList<string> parameters, out string? returnType,
        out IReadOnlyList<CodeToken> bodyTokens)
    {
        name = string.Empty;
        parameters = Array.Empty<string>();
        returnType = null;
        bodyTokens = Array.Empty<CodeToken>();

        // def nombre(...) / function nombre(...)
        var defIndex = FindIndex(tokens, t => t.IsWord("def") || t.IsWord("function"));
        if (defIndex >= 0)
        {
            var nameIndex = defIndex + 1;
            if (nameIndex < tokens.Count && tokens[nameIndex].Is("*")) nameIndex++;
            if (nameIndex < tokens.Count && tokens[nameIndex].Kind == CodeTokenKind.Identifier &&
                nameIndex + 1 < tokens.Count && tokens[nameIndex + 1].Is("("))
            {
                var close = Matching(tokens, nameIndex + 1, "(", ")");
                if (close > nameIndex + 1)
                {
                    name = tokens[nameIndex].Text;
                    parameters = ParameterNames(Slice(tokens, nameIndex + 2, close));
                    returnType = FunctionReturnTypeAfter(tokens, close + 1, language);
                    if (close + 1 < tokens.Count && tokens[close + 1].Is("=>"))
                        bodyTokens = BodyAfter(tokens, close + 2);
                    return true;
                }
            }

            // function anónima: function (...)
            if (nameIndex < tokens.Count && tokens[nameIndex].Is("("))
            {
                var close = Matching(tokens, nameIndex, "(", ")");
                if (close > nameIndex)
                {
                    name = "anónima";
                    parameters = ParameterNames(Slice(tokens, nameIndex + 1, close));
                    returnType = FunctionReturnTypeAfter(tokens, close + 1, language);
                    return true;
                }
            }
        }

        // Funciones flecha: 'const f = (x) => expr', '(x) => expr', 'const f = x => expr'.
        var arrow = FindIndex(tokens, t => t.Is("=>"));
        if (arrow > 0)
        {
            var open = FindLastIndex(tokens, arrow, t => t.Is("("));
            if (open >= 0)
            {
                var close = Matching(tokens, open, "(", ")");
                var assignBefore = FindLastIndex(tokens, open,
                    t => t.Kind == CodeTokenKind.Operator && AssignmentOperators.Contains(t.Text));
                if (close > open && close < arrow && (open == 0 || assignBefore >= 0))
                {
                    var declared = assignBefore > 0
                        ? LastIdentifier(Slice(tokens, 0, assignBefore))
                        : null;
                    name = declared ?? "anónima";
                    parameters = ParameterNames(Slice(tokens, open + 1, close));
                    bodyTokens = BodyAfter(tokens, arrow + 1);
                    return true;
                }
            }
            else if (DepthAt(tokens, arrow) == 0 && tokens[arrow - 1].Kind == CodeTokenKind.Identifier)
            {
                var assign = FindLastIndex(tokens, arrow,
                    t => t.Kind == CodeTokenKind.Operator && AssignmentOperators.Contains(t.Text));
                var declared = assign > 0 ? LastIdentifier(Slice(tokens, 0, assign)) : null;
                name = declared ?? "anónima";
                parameters = [tokens[arrow - 1].Text];
                bodyTokens = BodyAfter(tokens, arrow + 1);
                return true;
            }
        }

        // Lenguajes C: [atributos] [modificadores] [tipo] nombre[(<T>)](params) [calificadores]
        var firstParen = FirstParameterParen(tokens);
        if (firstParen <= 0) return false;

        var functionNameIndex = NameBeforeParen(tokens, firstParen);
        if (functionNameIndex < 0 || functionNameIndex >= firstParen) return false;
        if (tokens[functionNameIndex].Kind != CodeTokenKind.Identifier) return false;
        if (ControlWords.Contains(tokens[functionNameIndex].Text)) return false;
        if (tokens.Take(functionNameIndex).Any(t => NonFunctionPrefixWords.Contains(t.Text)))
            return false;
        if (functionNameIndex > 0 &&
            (tokens[functionNameIndex - 1].Is(".") || tokens[functionNameIndex - 1].Is("->")))
            return false;

        var assignBeforeParen = FindIndex(tokens,
            t => t.Kind == CodeTokenKind.Operator && AssignmentOperators.Contains(t.Text));
        if (assignBeforeParen >= 0 && assignBeforeParen < firstParen) return false;

        var typeStart = SkipPrefix(tokens, 0);
        if (typeStart < functionNameIndex && tokens[typeStart].Is("~")) typeStart++;

        var typeTokens = Slice(tokens, typeStart, functionNameIndex);
        if (typeTokens.Count > 0 && !TypeLike(typeTokens)) return false;

        var closeParams = Matching(tokens, firstParen, "(", ")");
        if (closeParams < 0) return false;

        var after = closeParams + 1;
        while (after < tokens.Count &&
               !tokens[after].Is("{") && !tokens[after].Is("=>") &&
               !tokens[after].Is(";") && !tokens[after].Is(":"))
        {
            if (tokens[after].Is("(") || tokens[after].Is("=")) return false;
            after++;
        }
        if (after >= tokens.Count) return false;

        // Método de TypeScript/C# con tipo de retorno después de los parámetros.
        if (tokens[after].Is(":"))
        {
            var typeEnd = FindIndex(tokens, after + 1,
                t => t.Is("{") || t.Is(";") || t.Is("=>"));
            if (typeEnd < 0) return false;
            var candidate = Slice(tokens, after + 1, typeEnd);
            // 'where T : new()' es una restricción genérica, no un tipo de
            // retorno: 'new' es palabra reservada, no identificador.
            var isInitializer = candidate.Count >= 2 &&
                                candidate[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
                                candidate[1].Is("(");
            if (!isInitializer)
            {
                if (!TypeLike(candidate)) return false;
                returnType = TypeText(candidate);
            }
            after = typeEnd;
            if (after >= tokens.Count) return false;
        }

        var terminator = tokens[after];
        if (terminator.Is(";"))
        {
            // Una firma sin cuerpo solo es declaración dentro de un tipo. Una llamada
            // como 'printf("hola");' no tiene tipo y debe seguir siendo una llamada.
            if (typeTokens.Count == 0 && string.IsNullOrEmpty(returnType) && !inTypeBody)
                return false;
        }
        else if (!terminator.Is("{") && !terminator.Is("=>"))
        {
            return false;
        }

        name = tokens[functionNameIndex].Text;
        parameters = ParameterNames(Slice(tokens, firstParen + 1, closeParams));
        if (typeTokens.Count > 0)
            returnType = TypeText(typeTokens);

        // Retorno final de C++: 'auto f() -> int'. El tipo real va tras '->',
        // no en los tokens iniciales ('auto' no es el tipo de retorno).
        var arrowIndex = FindIndex(tokens, closeParams + 1, t => t.Is("->"));
        if (arrowIndex > closeParams && arrowIndex < after)
        {
            var trailing = Slice(tokens, arrowIndex + 1, after);
            if (TypeLike(trailing))
                returnType = TypeText(trailing);
        }
        if (terminator.Is("=>"))
            bodyTokens = BodyAfter(tokens, after + 1);
        return true;
    }

    private static IReadOnlyList<string> ParameterNames(IReadOnlyList<CodeToken> inside)
    {
        // angleAware: 'M(Dictionary<string, int> mapa)' tiene dos parámetros,
        // no tres; la coma del genérico no separa.
        var parts = SplitParts(inside, ",", angleAware: true);
        var names = new List<string>();
        foreach (var part in parts)
        {
            if (names.Count >= 8)
            {
                // Marcador pronunciable: «…» se perdía al separar identificadores.
                names.Add("etc");
                break;
            }

            // En tipos anotados ('x: number') o valores por defecto ('x = 1') el
            // nombre es el identificador anterior al separador; en C ('int x') es el
            // último. 'self' es palabra reservada y no se lista como parámetro.
            // '(void)' en C/C++/Java significa sin parámetros, no un parámetro
            // llamado void (ahora que los nombres aceptan palabras clave).
            if (part.Count == 1 && part[0].IsWord("void")) continue;

            // Desestructuración ('{nombre, edad}' o '[a, b]'): cada identificador
            // interior es un parámetro a efectos de lectura.
            if (part.Count > 2 && (part[0].Is("{") || part[0].Is("[")))
            {
                foreach (var inner in part.Where(t => t.Kind == CodeTokenKind.Identifier))
                {
                    if (names.Count >= 8)
                        break;
                    names.Add(inner.Text);
                }
                continue;
            }

            var separator = FindIndex(part, t => t.Is(":") || t.Is("="));
            var identifier = separator > 0
                ? part.Take(separator).LastOrDefault(t => t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword)?.Text
                : LastIdentifier(part);
            if (identifier is null) continue;

            // Valor por defecto ('host = "localhost"'): no se pierde en silencio;
            // viaja codificado como «nombre=valor» y FormatParameters lo dice.
            var equals = FindIndex(part, t => t.Is("="));
            if (equals > 0 && equals + 1 < part.Count)
            {
                var valueTokens = Slice(part, equals + 1, part.Count);
                var defaultText = valueTokens.Count == 1 && valueTokens[0].Kind == CodeTokenKind.String
                    ? valueTokens[0].Text.Trim('"', '\'')
                    : string.Join(" ", valueTokens.Select(t => t.Text));
                if (defaultText.Length > 0)
                {
                    names.Add($"{identifier}={defaultText}");
                    continue;
                }
            }
            names.Add(identifier);
        }
        return names;
    }

    private static bool TryVariable(IReadOnlyList<CodeToken> left, out string name,
        out string? typeName, out int valueStart)
    {
        name = string.Empty;
        typeName = null;
        valueStart = 0;
        if (left.Count == 0) return false;

        // JS/TS: const | let | var nombre
        if (left.Count >= 2 && (left[0].IsWord("const") || left[0].IsWord("let") ||
                                left[0].IsWord("var")))
        {
            if (left[1].Kind == CodeTokenKind.Identifier)
            {
                name = left[1].Text;
                return true;
            }
        }

        // Se ignoran modificadores de acceso/estado: 'public int edad' es una
        // declaración con tipo, no una asignación con destino 'publicint edad'.
        var start = 0;
        while (start < left.Count && left[start].Kind == CodeTokenKind.Keyword &&
               ModifierWords.Contains(left[start].Text))
            start++;
        var typed = Slice(left, start, left.Count);

        // Python/TS anotado: nombre : Tipo
        if (typed.Count >= 3 && typed[0].Kind == CodeTokenKind.Identifier && typed[1].Is(":"))
        {
            name = typed[0].Text;
            typeName = typed[2].Text;
            return true;
        }

        // C con puntero: int * nombre
        if (typed.Count == 3 && typed[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            typed[1].Is("*") && typed[2].Kind == CodeTokenKind.Identifier)
        {
            name = typed[2].Text;
            typeName = typed[0].Text + "*";
            return true;
        }

        // Tipo + nombre: int edad, String nombre, List<int> datos, int[] valores.
        if (typed.Count >= 2 && typed[typed.Count - 1].Kind == CodeTokenKind.Identifier &&
            typed[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            typed.Take(typed.Count - 1).All(t =>
                t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword ||
                t.Is("[") || t.Is("]") || t.Is("*") || t.Is("<") || t.Is(">") || t.Is(",")))
        {
            name = typed[typed.Count - 1].Text;
            typeName = Join(Slice(typed, 0, typed.Count - 1));
            return true;
        }

        // Modificador + nombre sin tipo: 'const total', 'public edad'.
        if (typed.Count == 1 && typed[0].Kind == CodeTokenKind.Identifier && start > 0)
        {
            name = typed[0].Text;
            return true;
        }

        // Sin tipo: asignación sencilla (se narra como asignación, no como declaración).
        return false;
    }

    /// <summary>Incrementos y decrementos aislados: 'i++;', '--contador;'.</summary>
    private static ParsedStatement? TryIncrement(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        var index = FindIndex(tokens, t => t.Is("++") || t.Is("--"));
        if (index < 0) return null;

        var nameIndex = index == 0 ? index + 1 : index - 1;
        if (nameIndex < 0 || nameIndex >= tokens.Count ||
            tokens[nameIndex].Kind != CodeTokenKind.Identifier)
            return null;

        foreach (var token in tokens)
        {
            if (token.Is("++") || token.Is("--") || token.Is(";") ||
                token.Kind == CodeTokenKind.Identifier)
                continue;
            return null;
        }

        return new ParsedStatement(span.Line, span.Text, "increment", tokens,
            Name: tokens[nameIndex].Text, Operator: tokens[index].Text);
    }

    /// <summary>Declaraciones sin valor inicial ('int x;', 'let y;', 'x: int').</summary>
    private static ParsedStatement? TryDeclaration(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody)
    {
        var end = tokens.Count;
        while (end > 0 && tokens[end - 1].Is(";")) end--;
        var slice = Slice(tokens, 0, end);
        if (slice.Count == 0) return null;

        // Declaradores múltiples ('int a, b;'): quedarse con el último nombre
        // y tratar el resto como tipo sería inventar. Reserva literal.
        if (HasTopLevelComma(slice))
            return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);

        var start = 0;
        var declarationMarker = false;
        while (start < slice.Count && slice[start].Kind == CodeTokenKind.Keyword &&
               ModifierWords.Contains(slice[start].Text))
        {
            if (slice[start].IsWord("const") || slice[start].IsWord("let") ||
                slice[start].IsWord("var"))
                declarationMarker = true;
            start++;
        }
        if (start >= slice.Count) return null;

        var kind = inTypeBody ? "field" : "variable";

        // Anotación sin valor: 'x: int' (Python/TypeScript).
        if (language is "python" or "typescript" && start + 2 < slice.Count &&
            slice[start].Kind == CodeTokenKind.Identifier && slice[start + 1].Is(":"))
        {
            var typeTokens = Slice(slice, start + 2, slice.Count);
            if (TypeLike(typeTokens))
                return new ParsedStatement(span.Line, span.Text, kind, tokens,
                    Name: slice[start].Text, TypeName: TypeText(typeTokens));
        }

        // Solo queda el nombre: 'let y;' o 'const y;' sin tipo.
        if (start == slice.Count - 1 && slice[start].Kind == CodeTokenKind.Identifier)
        {
            if (!declarationMarker && !inTypeBody) return null;
            return new ParsedStatement(span.Line, span.Text, kind, tokens,
                Name: slice[start].Text);
        }

        // Tipo y nombre: 'int x;', 'private readonly List<int> _datos;'.
        if (slice.Count - start >= 2 && slice[^1].Kind == CodeTokenKind.Identifier)
        {
            var typeTokens = Slice(slice, start, slice.Count - 1);
            if (TypeLike(typeTokens))
                return new ParsedStatement(span.Line, span.Text, kind, tokens,
                    Name: slice[^1].Text, TypeName: TypeText(typeTokens));
        }

        return null;
    }

    private static bool TryCall(IReadOnlyList<CodeToken> tokens, out string name,
        out IReadOnlyList<CodeToken> args)
    {
        name = string.Empty;
        args = Array.Empty<CodeToken>();
        var open = FindIndex(tokens, t => t.Is("("));
        if (open <= 0) return false;
        var close = Matching(tokens, open, "(", ")");
        if (close < open) return false;
        if (tokens.Count > close + 1 && !tokens[close + 1].Is(";") && !tokens[close + 1].Is(")")) return false;
        // Callee: identificadores con '.', '::' y argumentos genéricos entre
        // '<' '>' («Obtener<int>(5)», «std::ToString()»). Sin balance de
        // ángulos no es una llamada sino una comparación («a < b(5)» no,
        // pero «a < b» ni siquiera llega aquí: no hay '(' de llamada).
        var angle = 0;
        var genericStart = -1;
        for (var i = 0; i < open; i++)
        {
            var callee = tokens[i];
            if (callee.Is("<"))
            {
                if (genericStart < 0) genericStart = i;
                angle++;
            }
            else if (callee.Is(">"))
            {
                angle--;
                if (angle < 0) return false;
            }
            else if (callee.Is(","))
            {
                if (angle == 0) return false;
            }
            else if (callee.Kind != CodeTokenKind.Identifier && !callee.Is(".") && !callee.Is("::") &&
                     callee.Kind != CodeTokenKind.Keyword)
            {
                return false;
            }
            else if (angle == 0 && callee.Kind == CodeTokenKind.Keyword)
            {
                return false;
            }
        }
        if (angle != 0) return false;
        // El nombre hablado omite los argumentos de tipo («Obtener»), igual que
        // una llamada normal; los ángulos no se oyen como comparaciones.
        name = Join(Slice(tokens, 0, genericStart >= 0 ? genericStart : open));
        args = Slice(tokens, open + 1, close);
        return true;
    }

    private static IReadOnlyList<CodeToken> ConditionTokens(IReadOnlyList<CodeToken> tokens, int start)
    {
        if (start >= tokens.Count) return Array.Empty<CodeToken>();
        if (tokens[start].Is("("))
        {
            var close = Matching(tokens, start, "(", ")");
            if (close > start) return Slice(tokens, start + 1, close);
        }
        var end = FindIndex(tokens, start, t => t.Is(":") || t.Is("{"));
        var condition = Slice(tokens, start, end < 0 ? tokens.Count : end);
        if (condition.Count > 0 && (condition[condition.Count - 1].IsWord("then") ||
                                    condition[condition.Count - 1].IsWord("do")))
            condition = Slice(condition, 0, condition.Count - 1);
        return condition;
    }

    private static int Matching(IReadOnlyList<CodeToken> tokens, int open, string left, string right)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Is(left)) depth++;
            else if (tokens[i].Is(right))
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static List<IReadOnlyList<CodeToken>> SplitParts(IReadOnlyList<CodeToken> tokens, string separator,
        bool angleAware = false)
    {
        var parts = new List<IReadOnlyList<CodeToken>>();
        var depth = 0;
        var angle = 0;
        var start = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("[") || tokens[i].Is("{")) depth++;
            else if (tokens[i].Is(")") || tokens[i].Is("]") || tokens[i].Is("}")) depth = Math.Max(0, depth - 1);
            else if (angleAware && tokens[i].Is("<")) angle++;
            else if (angleAware && tokens[i].Is(">")) angle = Math.Max(0, angle - 1);
            else if (angleAware && tokens[i].Is(">>")) angle = Math.Max(0, angle - 2);
            else if (depth == 0 && angle == 0 && tokens[i].Is(separator))
            {
                parts.Add(Slice(tokens, start, i));
                start = i + 1;
            }
        }
        parts.Add(Slice(tokens, start, tokens.Count));
        return parts;
    }

    private static IReadOnlyList<CodeToken> Slice(IReadOnlyList<CodeToken> tokens, int start, int end)
    {
        start = Math.Clamp(start, 0, tokens.Count);
        end = Math.Clamp(end, start, tokens.Count);
        if (start == end) return Array.Empty<CodeToken>();
        var slice = new CodeToken[end - start];
        for (var i = 0; i < slice.Length; i++)
            slice[i] = tokens[start + i];
        return slice;
    }

    private static int FindIndex(IReadOnlyList<CodeToken> tokens, Func<CodeToken, bool> predicate) =>
        FindIndex(tokens, 0, predicate);

    private static int FindIndex(IReadOnlyList<CodeToken> tokens, int start, Func<CodeToken, bool> predicate)
    {
        for (var i = start; i < tokens.Count; i++)
            if (predicate(tokens[i])) return i;
        return -1;
    }

    private static int FindLastIndex(IReadOnlyList<CodeToken> tokens, int end,
        Func<CodeToken, bool> predicate)
    {
        for (var i = Math.Min(end - 1, tokens.Count - 1); i >= 0; i--)
            if (predicate(tokens[i])) return i;
        return -1;
    }

    private static string? LastIdentifier(IReadOnlyList<CodeToken> tokens)
    {
        // En posición de nombre también vale una palabra reservada: un
        // parámetro JS llamado 'string' o 'type' no debe perderse.
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword) return tokens[i].Text;
        return null;
    }

    private static int[] BuildLineStarts(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int IndentOf(string source, int[] lineStarts, int line)
    {
        var index = lineStarts[Math.Clamp(line - 1, 0, lineStarts.Length - 1)];
        var end = line < lineStarts.Length ? lineStarts[line] : source.Length;
        var count = 0;
        while (index < end && (source[index] == ' ' || source[index] == '\t'))
        {
            count += source[index] == '\t' ? 4 : 1;
            index++;
        }
        return count;
    }

    private static string TrimQuotes(string text)
    {
        var i = 0;
        while (i < text.Length && "rRbBuUfF$@".IndexOf(text[i]) >= 0) i++;
        var quote = i < text.Length ? text[i] : '\0';
        if (quote is '"' or '\'')
        {
            var start = i + 1;
            var end = text.Length;
            if (end > start && text[end - 1] == quote) end--;
            return text[start..end];
        }
        return text;
    }

    private static string Join(IReadOnlyList<CodeToken> tokens) => string.Concat(tokens.Select(t => t.Text));

    private static string JoinSpaced(IReadOnlyList<CodeToken> tokens) =>
        string.Join(" ", tokens.Select(t => t.Text));

    private static string CommentText(string text)
    {
        var value = text.Trim();
        // '///' antes que '//': si no, quedaba una '/' y las etiquetas XML de
        // documentación («<summary>») se oían sin limpiar.
        var isDocComment = value.StartsWith("///", StringComparison.Ordinal);
        foreach (var marker in new[] { "///", "//", "/*", "<!--", "--", "#", "\"\"\"", "'''" })
        {
            if (!value.StartsWith(marker, StringComparison.Ordinal)) continue;
            value = value[marker.Length..];
            var closing = marker switch
            {
                "/*" => "*/",
                "<!--" => "-->",
                "\"\"\"" => "\"\"\"",
                "'''" => "'''",
                _ => string.Empty
            };
            if (closing.Length > 0 && value.EndsWith(closing, StringComparison.Ordinal))
                value = value[..^closing.Length];
            break;
        }
        var lines = value.Replace("\r\n", "\n").Split('\n')
            .Select(l => (l.Trim().TrimStart('*').Trim().TrimStart('/').Trim()))
            .Where(l => l.Length > 0);
        var joined = string.Join(" ", lines).Trim();
        if (!isDocComment)
            return joined;
        // Etiquetas XML de documentación («<summary>», «</summary>»): fuera,
        // queda solo el texto que el autor escribió para quien escucha.
        var sb = new System.Text.StringBuilder(joined.Length);
        var inTag = false;
        foreach (var c in joined)
        {
            if (c == '<') inTag = true;
            else if (c == '>') inTag = false;
            else if (!inTag) sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
