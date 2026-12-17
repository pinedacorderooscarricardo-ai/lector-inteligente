namespace Lector.Core.CodeAnalysis;

/// <summary>Etiquetas HTML/XML y declaraciones de tipo de documento.</summary>
internal static class MarkupParser
{
    /// <summary>
    /// Etiquetas HTML/XML con atributos, contenido en la misma línea y cierre. También
    /// reconoce pares clave/valor de documentos HTML/XML.
    /// </summary>
    internal static ParsedStatement? TryHtml(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        if (tokens.Count == 0) return null;
        var first = tokens[0];
        if (first.Is("<") && tokens.Count > 1 &&
            (tokens[1].Kind == CodeTokenKind.Identifier || (tokens[1].Is("/") && tokens.Count > 2)))
        {
            var closing = tokens[1].Is("/");
            var tagIndex = closing ? 2 : 1;
            var tag = tokens[tagIndex].Text;
            var closeAngle = TokenSpan.FindIndex(tokens, tagIndex + 1, t => t.Is(">"));
            var selfClosing = closeAngle > tagIndex + 1 && tokens[closeAngle - 1].Is("/");
            string? attributes = null;
            if (closeAngle > tagIndex + 1)
            {
                var attributesEnd = selfClosing ? closeAngle - 1 : closeAngle;
                attributes = TokenSpan.TextBetween(span, tokens[tagIndex], tokens[attributesEnd])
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
                    var nextOpen = TokenSpan.FindIndex(tokens, cursor + 1, t => t.Is("<"));
                    var runEnd = nextOpen < 0 ? tokens.Count : nextOpen;
                    if (runEnd > cursor + 1)
                    {
                        var run = (nextOpen < 0
                                ? span.Text[Math.Clamp(tokens[cursor].End - tokens[0].Start, 0, span.Text.Length)..]
                                : TokenSpan.TextBetween(span, tokens[cursor], tokens[nextOpen])).Trim();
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
                    cursor = TokenSpan.FindIndex(tokens, nextOpen + 1, t => t.Is(">"));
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

    /// <summary>Declaración de tipo de documento o de documento XML.</summary>
    internal static ParsedStatement? TryDoctype(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count < 3 || !tokens[0].Is("<")) return null;
        if (!tokens[1].Is("!") && !tokens[1].Is("?")) return null;
        if (!tokens[2].IsWord("doctype") && !tokens[2].IsWord("xml")) return null;

        var end = TokenSpan.FindIndex(tokens, 3, t => t.Is(">"));
        var valueTokens = TokenSpan.Slice(tokens, 3, end < 0 ? tokens.Count : end);
        return new ParsedStatement(span.Line, span.Text, "doctype", tokens,
            Name: tokens[2].Text, ValueTokens: valueTokens);
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
