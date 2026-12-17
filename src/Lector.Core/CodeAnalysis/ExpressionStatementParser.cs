namespace Lector.Core.CodeAnalysis;

/// <summary>Expresiones sueltas: await, new, llamadas y literales de texto.</summary>
internal static class ExpressionStatementParser
{
    internal static ParsedStatement? TryExpressionStatement(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language)
    {
        if (tokens.Count == 0) return null;
        var first = tokens[0];

        // Una espera de promesa conserva la llamada y su intención.
        if (first.IsWord("await") && tokens.Count > 1)
        {
            var awaited = TokenSpan.Slice(tokens, 1, tokens.Count);
            if (TryCall(awaited, out var awaitedName, out var awaitedArgs))
                return new ParsedStatement(span.Line, span.Text, "await", tokens,
                    Name: awaitedName, ValueTokens: awaitedArgs);
            return new ParsedStatement(span.Line, span.Text, "await", tokens,
                ValueTokens: awaited);
        }

        // Creación de instancias sin asignación: 'new Persona("Ana");'.
        if (first.IsWord("new") && tokens.Count > 1)
        {
            var created = TokenSpan.Slice(tokens, 1, tokens.Count);
            if (TryCall(created, out var createdName, out var createdArgs))
                return new ParsedStatement(span.Line, span.Text, "new", tokens,
                    Name: createdName, ValueTokens: createdArgs);
            // Instanciación genérica sin paréntesis: 'new List<int> { 1, 2 }'.
            // Los argumentos de tipo se retiran para no oírlos como «menor que».
            var genericOpen = TokenSpan.FindIndex(created, t => t.Is("<"));
            if (genericOpen > 0)
            {
                var genericClose = TokenSpan.Matching(created, genericOpen, "<", ">");
                if (genericClose > genericOpen &&
                    created.Take(genericOpen).All(t =>
                        t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword || t.Is(".") || t.Is("::")))
                {
                    return new ParsedStatement(span.Line, span.Text, "new", tokens,
                        Name: TokenSpan.Join(TokenSpan.Slice(created, 0, genericOpen)),
                        ValueTokens: TokenSpan.Slice(created, genericClose + 1, created.Count));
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
                Name: first.Text, ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count));

        // Comandos PHP habituales que no usan paréntesis.
        if (language == "php" && first.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            (first.IsWord("echo") || first.IsWord("print")))
            return new ParsedStatement(span.Line, span.Text, "call", tokens,
                Name: first.Text, ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count));

        // Docstring de Python y demás literales sueltos: su contenido es texto
        // para leer, no una instrucción «Código: …» sin interpretar.
        if (tokens.Count == 1 && tokens[0].Kind == CodeTokenKind.String)
        {
            var content = StandaloneStringContent(tokens[0].Text);
            if (content.Length > 0)
                return new ParsedStatement(span.Line, span.Text, "text", tokens, Value: content);
        }

        return null;
    }

    /// <summary>Contenido de un literal suelto, sin prefijos ni comillas.</summary>
    private static string StandaloneStringContent(string tokenText)
    {
        var i = 0;
        while (i < tokenText.Length && CodeVocabulary.StringPrefixCharacters.Contains(tokenText[i]))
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

    private static bool TryCall(IReadOnlyList<CodeToken> tokens, out string name,
        out IReadOnlyList<CodeToken> args)
    {
        name = string.Empty;
        args = Array.Empty<CodeToken>();
        var open = TokenSpan.FindIndex(tokens, t => t.Is("("));
        if (open <= 0) return false;
        var close = TokenSpan.Matching(tokens, open, "(", ")");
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
        name = TokenSpan.Join(TokenSpan.Slice(tokens, 0, genericStart >= 0 ? genericStart : open));
        args = TokenSpan.Slice(tokens, open + 1, close);
        return true;
    }
}
