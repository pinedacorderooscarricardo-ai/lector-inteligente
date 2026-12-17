namespace Lector.Core.CodeAnalysis;

/// <summary>Hojas de estilo: at-rules, selectores y declaraciones.</summary>
internal static class StyleSheetParser
{
    /// <summary>Hojas de estilo: at-rules, selectores y declaraciones.</summary>
    internal static ParsedStatement? TryCss(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        if (language != "css" || tokens.Count == 0)
            return null;

        var first = tokens[0];
        if (first.Is("@") && tokens.Count > 1)
            return new ParsedStatement(span.Line, span.Text, "at-rule", tokens,
                Name: tokens[1].Text,
                Value: TokenSpan.Join(TokenSpan.Slice(tokens, 2, tokens.Count)).TrimEnd('{').Trim());
        var openBrace = TokenSpan.FindIndex(tokens, t => t.Is("{"));
        if (openBrace > 0)
            return new ParsedStatement(span.Line, span.Text, "selector", tokens,
                Name: span.Text[..Math.Max(0, tokens[openBrace].Start - tokens[0].Start)].Trim());
        var cssColon = TokenSpan.FindIndex(tokens, t => t.Is(":"));
        if (cssColon > 0)
            // Kind propio: reusar "property" hacía narrar las declaraciones
            // CSS como miembros de código («Propiedad color, que devuelve…»).
            return new ParsedStatement(span.Line, span.Text, "css-declaration", tokens,
                Name: TokenSpan.Join(TokenSpan.Slice(tokens, 0, cssColon)).Trim(),
                ValueTokens: TokenSpan.Slice(tokens, cssColon + 1, tokens.Count)
                    .TakeWhile(t => !t.Is(";") && !t.Is(",")).ToArray());

        return null;
    }
}
