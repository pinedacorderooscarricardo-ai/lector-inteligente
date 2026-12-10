namespace Lector.Core.CodeAnalysis;

/// <summary>Condicionales, bucles, excepciones, retornos y saltos.</summary>
internal static class ControlFlowParser
{
    /// <summary>Bucles 'foreach' con o sin paréntesis.</summary>
    private static ParsedStatement? ClassifyForEach(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        var open = TokenSpan.FindIndex(tokens, t => t.Is("("));
        if (open >= 0)
        {
            var close = TokenSpan.Matching(tokens, open, "(", ")");
            if (close > open)
            {
                var inside = TokenSpan.Slice(tokens, open + 1, close);
                var inIndex = TokenSpan.FindIndex(inside, t => t.IsWord("in"));
                if (inIndex > 0)
                {
                    return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                        Name: TokenSpan.LastIdentifier(TokenSpan.Slice(inside, 0, inIndex)),
                        ValueTokens: TokenSpan.Slice(inside, inIndex + 1, inside.Count));
                }
            }
        }

        var fallback = TokenSpan.FindIndex(tokens, t => t.IsWord("in"));
        if (fallback > 1)
        {
            return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                Name: TokenSpan.LastIdentifier(TokenSpan.Slice(tokens, 1, fallback)),
                ValueTokens: TokenSpan.Slice(tokens, fallback + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(":")).ToArray());
        }

        return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);
    }

    internal static ParsedStatement? TryControlFlow(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language)
    {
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
            var condition = TokenSpan.ConditionTokens(tokens, conditionStart);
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
                var close = TokenSpan.Matching(tokens, 1, "(", ")");
                if (close > 1)
                {
                    var inside = TokenSpan.Slice(tokens, 2, close);
                    var separator = inside.FirstOrDefault(t => t.Is(";"));
                    if (separator is not null)
                    {
                        var parts = TokenSpan.SplitParts(inside, ";").Take(3).ToArray();
                        return new ParsedStatement(span.Line, span.Text, "for", tokens,
                            Parts: parts.Select(p => TokenSpan.JoinSpaced(p)).ToArray(),
                            PartTokens: parts);
                    }
                    var ofIndex = TokenSpan.FindIndex(inside, t => t.IsWord("of") || t.IsWord("in"));
                    if (ofIndex >= 0)
                    {
                        var name = TokenSpan.LastIdentifier(TokenSpan.Slice(inside, 0, ofIndex));
                        return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                            Name: name, ValueTokens: TokenSpan.Slice(inside, ofIndex + 1, inside.Count));
                    }
                }
            }
            var inIndex = TokenSpan.FindIndex(tokens, t => t.IsWord("in"));
            if (inIndex > 1)
                return new ParsedStatement(span.Line, span.Text, "foreach", tokens,
                    Name: TokenSpan.LastIdentifier(TokenSpan.Slice(tokens, 1, inIndex)),
                    ValueTokens: TokenSpan.Slice(tokens, inIndex + 1, tokens.Count).TakeWhile(t => !t.Is(":")).ToArray());
        }

        if (first.IsWord("while"))
            return new ParsedStatement(span.Line, span.Text, "while", tokens,
                ValueTokens: TokenSpan.ConditionTokens(tokens, 1));

        if (first.IsWord("do"))
            return new ParsedStatement(span.Line, span.Text, "do", tokens);

        if (first.IsWord("with"))
        {
            // 'WITH cte AS (...) SELECT ...' es SQL (CTE), no el 'with' de Python:
            // la evidencia SQL ('as' seguido de '(' o una sentencia directa) manda.
            // Se comprueba aquí porque esta rama va antes que TrySql.
            var asIndex = TokenSpan.FindIndex(tokens, t => t.IsWord("as"));
            var isCte = asIndex > 1 && asIndex + 1 < tokens.Count && tokens[asIndex + 1].Is("(");
            var directSql = tokens.Count > 1 && CodeVocabulary.SqlStarters.Contains(tokens[1].Text);
            if (isCte || directSql)
                return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                    SqlText: span.Text.Trim().TrimEnd(';'));
            return new ParsedStatement(span.Line, span.Text, "with", tokens,
                ValueTokens: TokenSpan.ConditionTokens(tokens, 1));
        }

        if (language == "bash" && (first.IsWord("fi") || first.IsWord("done")))
            return new ParsedStatement(span.Line, span.Text, "end", tokens);

        // Excepciones.
        if (first.IsWord("try"))
            return new ParsedStatement(span.Line, span.Text, "try", tokens);
        if (first.IsWord("catch") || first.IsWord("except"))
            return new ParsedStatement(span.Line, span.Text, "catch", tokens,
                ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is("{") && !t.Is(":")).ToArray());
        if (first.IsWord("finally"))
            return new ParsedStatement(span.Line, span.Text, "finally", tokens);
        if (first.IsWord("throw") || first.IsWord("raise"))
            return new ParsedStatement(span.Line, span.Text, "throw", tokens,
                ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count));

        // Retornos.
        if (first.IsWord("return") || first.IsWord("yield"))
            return new ParsedStatement(span.Line, span.Text, "return", tokens,
                ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is(";")).ToArray());

        // Switch / case.
        if (first.IsWord("switch"))
            return new ParsedStatement(span.Line, span.Text, "switch", tokens,
                ValueTokens: TokenSpan.ConditionTokens(tokens, 1));
        if (first.IsWord("case"))
            return new ParsedStatement(span.Line, span.Text, "case", tokens,
                ValueTokens: TokenSpan.Slice(tokens, 1, tokens.Count).TakeWhile(t => !t.Is(":")).ToArray());
        if (first.IsWord("default") && tokens.Count > 1 && tokens[1].Is(":"))
            return new ParsedStatement(span.Line, span.Text, "case", tokens);

        // Saltos de control.
        if (first.IsWord("break") || first.IsWord("continue") || first.IsWord("pass"))
            return new ParsedStatement(span.Line, span.Text, "jump", tokens, Name: first.Text);

        return null;
    }
}
