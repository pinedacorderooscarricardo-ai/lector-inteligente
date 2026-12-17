namespace Lector.Core.CodeAnalysis;

/// <summary>Decoradores, atributos, directivas de preprocesador e importaciones.</summary>
internal static class DecoratorDirectiveParser
{
    internal sealed record LeadingSplit(IReadOnlyList<CodeToken> Leading, IReadOnlyList<CodeToken> Rest);

    /// <summary>
    /// Separa un decorador ('@app.route("/")') o atributo de C# ('[HttpGet]')
    /// inicial cuando en la misma instrucción sigue una declaración.
    /// </summary>
    internal static LeadingSplit? SplitLeadingDecorator(IReadOnlyList<CodeToken> tokens, string? language)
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
                var close = TokenSpan.Matching(tokens, i, "(", ")");
                if (close < 0) return null;
                i = close + 1;
            }
            return SplitAt(tokens, i);
        }

        if (tokens[0].Is("[") && language is "csharp" or "java" or "c" or "cpp")
        {
            var close = TokenSpan.Matching(tokens, 0, "[", "]");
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
        var rest = TokenSpan.Slice(tokens, consumed, tokens.Count);
        if (rest.Count == 0 || rest.All(t => t.Is(";"))) return null;
        return new LeadingSplit(TokenSpan.Slice(tokens, 0, consumed), rest);
    }

    internal static string TokensText(string source, IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count == 0) return string.Empty;
        var first = tokens[0];
        var last = tokens[^1];
        return first.Start <= last.End && last.End <= source.Length
            ? source[first.Start..last.End]
            : string.Join(" ", tokens.Select(t => t.Text));
    }

    /// <summary>Decoradores: '@app.route("/")' o '@staticmethod'.</summary>
    internal static ParsedStatement? TryDecorator(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count < 2 || !tokens[0].Is("@")) return null;

        var open = TokenSpan.FindIndex(tokens, 1, t => t.Is("("));
        var end = open > 0 ? open : tokens.Count;
        var name = TokenSpan.Join(TokenSpan.Slice(tokens, 1, end));
        if (name.Length == 0) return null;

        IReadOnlyList<CodeToken>? args = null;
        if (open > 0)
        {
            var close = TokenSpan.Matching(tokens, open, "(", ")");
            if (close > open) args = TokenSpan.Slice(tokens, open + 1, close);
        }

        return new ParsedStatement(span.Line, span.Text, "decorator", tokens, Name: name,
            ValueTokens: args);
    }

    /// <summary>Atributos de C#/Java/C++: '[HttpGet]' o '[Route("api")]'.</summary>
    internal static ParsedStatement? TryAttribute(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language)
    {
        if (language is not ("csharp" or "java" or "c" or "cpp")) return null;
        if (tokens.Count == 0 || !tokens[0].Is("[")) return null;

        var close = TokenSpan.Matching(tokens, 0, "[", "]");
        if (close < 0) return null;

        var rest = TokenSpan.Slice(tokens, close + 1, tokens.Count);
        if (rest.Any(t => !t.Is(";"))) return null;

        var inside = TokenSpan.Slice(tokens, 1, close);
        if (inside.Count == 0) return null;

        var open = TokenSpan.FindIndex(inside, t => t.Is("("));
        var end = open > 0 ? open : inside.Count;
        var name = TokenSpan.Join(TokenSpan.Slice(inside, 0, end));
        if (name.Length == 0) return null;

        IReadOnlyList<CodeToken>? args = null;
        if (open > 0)
        {
            var argsClose = TokenSpan.Matching(inside, open, "(", ")");
            if (argsClose > open) args = TokenSpan.Slice(inside, open + 1, argsClose);
        }

        return new ParsedStatement(span.Line, span.Text, "attribute", tokens, Name: name,
            ValueTokens: args);
    }

    /// <summary>Directivas de preprocesador que no son importaciones ('#define', '#pragma').</summary>
    internal static ParsedStatement? TryPreprocessor(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count < 2 || !tokens[0].Is("#")) return null;
        return new ParsedStatement(span.Line, span.Text, "preprocessor", tokens,
            Name: tokens[1].Text, ValueTokens: TokenSpan.Slice(tokens, 2, tokens.Count));
    }

    internal static bool TryImport(IReadOnlyList<CodeToken> tokens, out string module)
    {
        module = string.Empty;
        if (tokens.Count < 2) return false;

        var start = 0;
        if (tokens[0].Is("#") && tokens.Count > 1 && tokens[1].IsWord("include")) start = 1;
        if (start >= tokens.Count || !CodeVocabulary.ImportWords.Contains(tokens[start].Text)) return false;

        // 'using (recurso)' y 'using var x' no son importaciones de C#.
        if (tokens[start].IsWord("using") && start + 1 < tokens.Count &&
            (tokens[start + 1].Is("(") || tokens[start + 1].IsWord("var") ||
             tokens[start + 1].IsWord("await")))
            return false;

        // Con espacios entre tokens y sin espacios alrededor de '.': la
        // concatenación directa pegaba palabras ('abcimportOrderedDict').
        module = System.Text.RegularExpressions.Regex.Replace(
            TokenSpan.JoinSpaced(TokenSpan.Slice(tokens, start + 1, tokens.Count)), @"\s*\.\s*", ".")
            .Replace("< ", "<").Replace(" >", ">")
            .Trim().TrimEnd(';').Trim();
        return module.Length > 0;
    }
}
