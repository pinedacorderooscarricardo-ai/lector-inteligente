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
    bool SelfClosing = false);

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
        "if", "else", "elif", "for", "while", "do", "switch", "case", "default", "try",
        "catch", "except", "finally", "return", "yield", "throw", "raise", "with", "break", "continue"
    };

    private static readonly HashSet<string> ModifierWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "public", "private", "protected", "static", "virtual", "override", "async", "final",
        "const", "extern", "readonly", "abstract", "sealed", "declare", "export", "default", "inline"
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
        "=", "+=", "-=", "*=", "/=", "%=", "??=", "&=", "|=", "^="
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
                else if (!pendingBlock)
                {
                    while (indentStack.Count > 1 && indent < indentStack[^1])
                        indentStack.RemoveAt(indentStack.Count - 1);
                }
                depth = indentStack.Count - 1;
            }
            else
            {
                depth = Math.Max(0, previousBraceDepth - leadingCloses);
            }

            ParsedStatement? parsed;
            ParsedStatement? inlineSuite = null;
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
                parsed = Classify(span, classifyTokens, language);
                if (parsed is null) continue; // estructura puramente estructural
                parsed = parsed with { CommentTail = span.CommentTail is null ? null : CommentText(span.CommentTail) };
                if (indentation)
                    inlineSuite = TryInlineSuite(source, span, codeTokens, parsed, language);
            }

            parsed = parsed with { Depth = depth };
            result.Add(parsed);
            if (inlineSuite is not null)
                result.Add(inlineSuite with { Depth = depth + 1 });

            if (indentation && BlockKinds.Contains(parsed.Kind) && span.Tokens.Count > 0 &&
                span.Tokens[span.Tokens.Count - 1].Is(":"))
                pendingBlock = true;
        }

        return result;
    }

    /// <summary>
    /// En Python y Bash una estructura puede llevar su cuerpo en la misma línea después
    /// de ':' ('if activo: ejecutar()'). Esa instrucción interior se conserva como una
    /// estructura anidada en lugar de descartarse al narrar el encabezado.
    /// </summary>
    private static ParsedStatement? TryInlineSuite(string source, CodeStatementSpan span,
        IReadOnlyList<CodeToken> codeTokens, ParsedStatement header, string? language)
    {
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

        var first = inline[0];
        var last = inline[^1];
        var text = last.End <= source.Length && first.Start <= last.End
            ? source[first.Start..last.End]
            : string.Join(" ", inline.Select(t => t.Text));
        return Classify(new CodeStatementSpan(span.Line, text, inline), inline, language);
    }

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
        string? language)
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
                var inner = Classify(span, rest, language);
                if (inner is not null) return inner;
            }
        }

        // Importaciones y directivas.
        if (TryImport(tokens, out var module))
            return new ParsedStatement(span.Line, span.Text, "import", tokens, Value: module);

        // Clases, interfaces, estructuras y enumeraciones.
        if (TryClass(tokens, out var classKind, out var className))
            return new ParsedStatement(span.Line, span.Text, classKind, tokens, Name: className,
                TypeName: classKind);

        // Funciones, métodos y constructores.
        if (TryFunction(tokens, out var functionName, out var parameters, out var returnType))
            return new ParsedStatement(span.Line, span.Text, "function", tokens, Name: functionName,
                Parameters: parameters, TypeName: returnType);

        var first = tokens[0];

        // Condicionales (incluido 'else if': se comprueba antes que el 'else' simple).
        if (first.IsWord("if") || first.IsWord("elif") ||
            (first.IsWord("else") && tokens.Count > 1 && tokens[1].IsWord("if")))
        {
            var kind = first.IsWord("elif") || (first.IsWord("else") && tokens.Count > 1 && tokens[1].IsWord("if"))
                ? "elseif" : "if";
            var conditionStart = kind == "elseif" ? 2 : 1;
            var condition = ConditionTokens(tokens, conditionStart);
            return new ParsedStatement(span.Line, span.Text, kind, tokens, ValueTokens: condition);
        }

        if (first.IsWord("else"))
            return new ParsedStatement(span.Line, span.Text, "else", tokens);

        // Bucles.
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

        // Tipo de TypeScript: 'type Usuario = { ... }'.
        if (language == "typescript" && first.IsWord("type") && tokens.Count > 1 &&
            tokens[1].Kind == CodeTokenKind.Identifier)
            return new ParsedStatement(span.Line, span.Text, "type", tokens,
                Name: tokens[1].Text);

        if (TrySql(span, tokens) is { } sql)
            return sql;

        if (TryHtml(span, tokens, language) is { } html)
            return html;

        if (TryCss(span, tokens, language) is { } css)
            return css;

        // JSON: se conserva cada par clave/valor del objeto o arreglo.
        if (language == "json")
            return new ParsedStatement(span.Line, span.Text, "json", tokens);

        if (TryAssignment(span, tokens) is { } assignment)
            return assignment;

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

        // Reserva: se conserva el contenido original sin inventar una estructura.
        return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);
    }

    /// <summary>
    /// Reconoce sentencias SQL. 'WITH' solo inicia SQL cuando va seguido de otra
    /// sentencia SQL (WITH cte AS (...)); en Python abre un bloque.
    /// </summary>
    private static ParsedStatement? TrySql(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens)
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
            return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                SqlText: span.Text.Trim().TrimEnd(';'));

        return null;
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
                var nextOpen = FindIndex(tokens, closeAngle + 1, t => t.Is("<"));
                if (nextOpen > closeAngle + 1)
                    content = TextBetween(span, tokens[closeAngle], tokens[nextOpen]).Trim();
                if (nextOpen > 0 && nextOpen + 1 < tokens.Count && tokens[nextOpen + 1].Is("/"))
                    hasClosingTag = true;
            }

            return new ParsedStatement(span.Line, span.Text, "html", tokens, Tag: tag,
                IsClosingTag: closing, Attributes: NullIfEmpty(attributes), Content: NullIfEmpty(content),
                HasClosingTag: hasClosingTag, SelfClosing: selfClosing);
        }

        if (language is "html" or "xml" &&
            FindIndex(tokens, t => t.Is(":")) is var colon && colon > 0)
        {
            var key = tokens[0].Kind == CodeTokenKind.String
                ? TrimQuotes(tokens[0].Text)
                : tokens[0].Text;
            return new ParsedStatement(span.Line, span.Text, "property", tokens,
                Name: key, ValueTokens: Slice(tokens, colon + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(";") && !t.Is(",")).ToArray());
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
            return new ParsedStatement(span.Line, span.Text, "property", tokens,
                Name: Join(Slice(tokens, 0, cssColon)).Trim(),
                ValueTokens: Slice(tokens, cssColon + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(";") && !t.Is(",")).ToArray());

        return null;
    }

    /// <summary>Declaraciones de variables y asignaciones.</summary>
    private static ParsedStatement? TryAssignment(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        var assignIndex = FindIndex(tokens, t => t.Kind == CodeTokenKind.Operator &&
            AssignmentOperators.Contains(t.Text));
        if (assignIndex <= 0)
            return null;

        var left = Slice(tokens, 0, assignIndex);
        var right = Slice(tokens, assignIndex + 1, tokens.Count);
        var op = tokens[assignIndex].Text;

        if (TryVariable(left, out var name, out var typeName, out var valueStart))
            return new ParsedStatement(span.Line, span.Text, "variable", tokens,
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

        module = Join(Slice(tokens, start + 1, tokens.Count)).TrimEnd(';');
        return module.Length > 0;
    }

    private static bool TryClass(IReadOnlyList<CodeToken> tokens, out string kind, out string name)
    {
        kind = string.Empty;
        name = string.Empty;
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
        return true;
    }

    private static bool TryFunction(IReadOnlyList<CodeToken> tokens, out string name,
        out IReadOnlyList<string> parameters, out string? returnType)
    {
        name = string.Empty;
        parameters = Array.Empty<string>();
        returnType = null;

        // def nombre(...) / function nombre(...)
        var defIndex = FindIndex(tokens, t => t.IsWord("def") || t.IsWord("function"));
        if (defIndex >= 0 && defIndex + 1 < tokens.Count && defIndex + 2 < tokens.Count &&
            tokens[defIndex + 2].Is("("))
        {
            var close = Matching(tokens, defIndex + 2, "(", ")");
            if (close > defIndex + 2)
            {
                name = tokens[defIndex + 1].Text;
                parameters = ParameterNames(Slice(tokens, defIndex + 3, close));
                return true;
            }
        }

        // function anónima: function (...)
        if (defIndex >= 0 && defIndex + 1 < tokens.Count && tokens[defIndex + 1].Is("("))
        {
            var close = Matching(tokens, defIndex + 1, "(", ")");
            if (close > defIndex + 1)
            {
                name = "anónima";
                parameters = ParameterNames(Slice(tokens, defIndex + 2, close));
                return true;
            }
        }

        // Flecha: (...) => o nombre => ...
        var arrow = FindIndex(tokens, t => t.Is("=>"));
        if (arrow > 0)
        {
            var open = FindLastIndex(tokens, arrow, t => t.Is("("));
            if (open >= 0)
            {
                var close = Matching(tokens, open, "(", ")");
                if (close > open && close < arrow)
                {
                    var nameIdx = FindLastIndex(tokens, open, t => t.Kind == CodeTokenKind.Identifier);
                    name = nameIdx >= 0 ? tokens[nameIdx].Text : "anónima";
                    parameters = ParameterNames(Slice(tokens, open + 1, close));
                    return true;
                }
            }
            if (tokens[arrow - 1].Kind == CodeTokenKind.Identifier)
            {
                name = tokens[arrow - 1].Text;
                parameters = [name];
                return true;
            }
        }

        // Lenguajes C: [modificadores] [tipo] nombre(parámetros) { ...
        var i = 0;
        while (i < tokens.Count && tokens[i].Kind == CodeTokenKind.Keyword &&
               ModifierWords.Contains(tokens[i].Text)) i++;
        if (i < tokens.Count && tokens[i].Is("~")) i++;
        if (i >= tokens.Count) return false;

        var nameIndex = i;
        if (i + 1 < tokens.Count && tokens[i + 1].Kind == CodeTokenKind.Identifier &&
            tokens[i].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword)
        {
            returnType = tokens[i].Text;
            nameIndex = i + 1;
        }
        if (nameIndex + 1 >= tokens.Count) return false;
        if (tokens[nameIndex].Kind != CodeTokenKind.Identifier) return false;
        if (ControlWords.Contains(tokens[nameIndex].Text)) return false;
        if (!tokens[nameIndex + 1].Is("(")) return false;

        var end = Matching(tokens, nameIndex + 1, "(", ")");
        if (end < 0 || end + 1 >= tokens.Count) return false;
        if (!tokens[end + 1].Is("{") && !tokens[end + 1].Is("=>") && !tokens[end + 1].Is(":")) return false;

        name = tokens[nameIndex].Text;
        parameters = ParameterNames(Slice(tokens, nameIndex + 2, end));
        return true;
    }

    private static IReadOnlyList<string> ParameterNames(IReadOnlyList<CodeToken> inside)
    {
        var parts = SplitParts(inside, ",");
        var names = new List<string>();
        foreach (var part in parts)
        {
            if (names.Count >= 8)
            {
                names.Add("…");
                break;
            }

            // En tipos anotados ('x: number') o valores por defecto ('x = 1') el
            // nombre es el identificador anterior al separador; en C ('int x') es el
            // último. 'self' es palabra reservada y no se lista como parámetro.
            var separator = FindIndex(part, t => t.Is(":") || t.Is("="));
            var identifier = separator > 0
                ? part.Take(separator).LastOrDefault(t => t.Kind == CodeTokenKind.Identifier)?.Text
                : LastIdentifier(part);
            if (identifier is not null) names.Add(identifier);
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
        if (tokens.Take(open).Any(t => t.Kind != CodeTokenKind.Identifier && !t.Is("."))) return false;
        name = Join(Slice(tokens, 0, open));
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

    private static List<IReadOnlyList<CodeToken>> SplitParts(IReadOnlyList<CodeToken> tokens, string separator)
    {
        var parts = new List<IReadOnlyList<CodeToken>>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("[") || tokens[i].Is("{")) depth++;
            else if (tokens[i].Is(")") || tokens[i].Is("]") || tokens[i].Is("}")) depth = Math.Max(0, depth - 1);
            else if (depth == 0 && tokens[i].Is(separator))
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
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Kind == CodeTokenKind.Identifier) return tokens[i].Text;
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
        foreach (var marker in new[] { "//", "/*", "<!--", "--", "#", "\"\"\"", "'''" })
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
            .Select(l => l.Trim().TrimStart('*').Trim())
            .Where(l => l.Length > 0);
        return string.Join(" ", lines).Trim();
    }
}
