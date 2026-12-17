using Lector.Core.Configuration;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Identifica declaraciones, funciones, clases, condicionales, bucles, importaciones,
/// retornos, excepciones y bloques anidados a partir de tokens, no de texto sin procesar.
/// Por eso una palabra clave dentro de una cadena o comentario nunca se interpreta
/// como estructura. Si no reconoce una construcción, conserva el contenido original en
/// una instrucción de reserva.
/// </summary>
internal static class CodeStructureParser
{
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
                var comment = string.Join(" ", span.Tokens.Select(t => CommentTextNormalizer.CommentText(t.Text)));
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
                    if (skip > 0) classifyTokens = TokenSpan.Slice(classifyTokens, skip, classifyTokens.Length).ToArray();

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
                if (DecoratorDirectiveParser.SplitLeadingDecorator(classifyTokens, language) is { } split &&
                    Classify(new CodeStatementSpan(span.Line, DecoratorDirectiveParser.TokensText(source, split.Leading), split.Leading),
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
                parsed = parsed with { CommentTail = span.CommentTail is null ? null : CommentTextNormalizer.CommentText(span.CommentTail) };

                // Cuerpos inline anidados ('if (a) if (b) uno();'): se extraen
                // en cadena mientras la instrucción interior sea a su vez una
                // cabecera con cuerpo en la misma línea.
                var suiteHeader = parsed;
                IReadOnlyList<CodeToken> suiteTokens = inlineTokens;
                while (true)
                {
                    // Cota defensiva: cada suite extraída consume al menos un
                    // token (el cuerpo es un sufijo estrictamente menor), así
                    // que jamás puede haber más suites que tokens. Si un
                    // parser devolviera un cuerpo sin consumir, esto corta el
                    // bucle en vez de ciclar para siempre con código malformado.
                    if (inlineSuites.Count > codeTokens.Length) break;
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
                        suiteTokens = TokenSpan.Slice(suiteTokens, bodyStart, suiteTokens.Count);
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

            if (indentation && CodeVocabulary.BlockKinds.Contains(parsed.Kind) && span.Tokens.Count > 0 &&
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
        IReadOnlyList<CodeToken> codeTokens, ParsedStatement header, string? language,
        out IReadOnlyList<CodeToken> bodyTokens)
    {
        bodyTokens = Array.Empty<CodeToken>();
        if (!CodeVocabulary.BlockKinds.Contains(header.Kind) || codeTokens.Count == 0) return null;

        var colon = TokenSpan.FirstTopLevelIndex(codeTokens, ":");
        if (colon <= 0 || colon >= codeTokens.Count - 1) return null;

        var inline = TokenSpan.Slice(codeTokens, colon + 1, codeTokens.Count);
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
            var open = TokenSpan.FindIndex(codeTokens, t => t.Is("("));
            if (open < 0) return null;
            var close = TokenSpan.Matching(codeTokens, open, "(", ")");
            if (close < 0) return null;
            start = close + 1;
        }

        if (start <= 0 || start >= codeTokens.Count) return null;
        if (codeTokens[start].Is("{")) return null;

        var body = TokenSpan.Slice(codeTokens, start, codeTokens.Count);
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
                var rest = TokenSpan.Slice(tokens, 3, tokens.Count);
                var end = rest.Count;
                while (end > 0 && (rest[end - 1].Is("?") || rest[end - 1].Is(">") || rest[end - 1].Is(";")))
                    end--;
                rest = TokenSpan.Slice(rest, 0, end);
                if (rest.Count == 0)
                    return new ParsedStatement(span.Line, span.Text, "php", tokens, Value: "bloque PHP");
                var inner = Classify(span, rest, language, inTypeBody);
                if (inner is not null) return inner;
            }
        }

        // Atributos y decoradores en una línea propia. En CSS '@' abre una
        // at-rule (@media, @import, @keyframes): no es un decorador.
        if (language != "css" && tokens[0].Is("@") &&
            DecoratorDirectiveParser.TryDecorator(span, tokens) is { } decorator)
            return decorator;
        if (tokens[0].Is("[") && DecoratorDirectiveParser.TryAttribute(span, tokens, language) is { } attribute)
            return attribute;

        // Preprocesador C/C++: '#include' se trata como importación y el resto se
        // conserva como directiva, sin inventar una estructura del lenguaje.
        if (tokens[0].Is("#") && tokens.Count > 1)
        {
            if (tokens[1].IsWord("include") && DecoratorDirectiveParser.TryImport(tokens, out var included))
                return new ParsedStatement(span.Line, span.Text, "import", tokens, Value: included);
            return DecoratorDirectiveParser.TryPreprocessor(span, tokens);
        }

        // Importaciones y directivas.
        if (DecoratorDirectiveParser.TryImport(tokens, out var module))
            return new ParsedStatement(span.Line, span.Text, "import", tokens, Value: module);

        // Espacios de nombres.
        if (tokens[0].IsWord("namespace") && tokens.Count > 1)
        {
            var namespaceName = TokenSpan.Join(TokenSpan.Slice(tokens, 1, tokens.Count)).TrimEnd('{').Trim();
            if (namespaceName.Length > 0)
                return new ParsedStatement(span.Line, span.Text, "namespace", tokens,
                    Name: namespaceName);
        }

        // Clases, interfaces, estructuras y enumeraciones.
        if (DeclarationParser.TryClass(tokens, out var classKind, out var className, out var classBases))
            return new ParsedStatement(span.Line, span.Text, classKind, tokens, Name: className,
                TypeName: classKind, BaseList: classBases);

        // Condicionales, bucles, excepciones, retornos y saltos.
        if (ControlFlowParser.TryControlFlow(span, tokens, language) is { } controlFlow)
            return controlFlow;

        var first = tokens[0];

        // Tipo de TypeScript: 'type Usuario = { ... }'.
        if (language == "typescript" && first.IsWord("type") && tokens.Count > 1 &&
            tokens[1].Kind == CodeTokenKind.Identifier)
        {
            var assign = TokenSpan.FindIndex(tokens, t => t.Is("="));
            var valueTokens = assign > 0
                ? TokenSpan.Slice(tokens, assign + 1, tokens.Count).TakeWhile(t => !t.Is(";")).ToArray()
                : null;
            return new ParsedStatement(span.Line, span.Text, "type", tokens,
                Name: tokens[1].Text, ValueTokens: valueTokens);
        }

        if (SqlStatementParser.TrySql(span, tokens, language) is { } sql)
            return sql;

        if (MarkupParser.TryDoctype(span, tokens) is { } doctype)
            return doctype;

        if (MarkupParser.TryHtml(span, tokens, language) is { } html)
            return html;

        if (StyleSheetParser.TryCss(span, tokens, language) is { } css)
            return css;

        // JSON: se conserva cada par clave/valor del objeto o arreglo.
        if (language == "json")
            return new ParsedStatement(span.Line, span.Text, "json", tokens);

        // Propiedades (C#, TypeScript) antes que funciones: 'int Edad => _edad'
        // es un miembro con cuerpo de expresión, no una función.
        if (DeclarationParser.TryProperty(span, tokens, language, inTypeBody) is { } property)
            return property;

        if (FunctionParser.TryFunction(tokens, language, inTypeBody, out var functionName, out var parameters,
                out var returnType, out var bodyTokens))
            return new ParsedStatement(span.Line, span.Text, "function", tokens, Name: functionName,
                Parameters: parameters, TypeName: returnType, ValueTokens: bodyTokens);

        if (DeclarationParser.TryAssignment(span, tokens, inTypeBody) is { } assignment)
            return assignment;

        if (DeclarationParser.TryIncrement(span, tokens) is { } increment)
            return increment;

        if (DeclarationParser.TryDeclaration(span, tokens, language, inTypeBody) is { } declaration)
            return declaration;

        if (ExpressionStatementParser.TryExpressionStatement(span, tokens, language) is { } expression)
            return expression;

        // Reserva: se conserva el contenido original sin inventar una estructura.
        return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);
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
}
