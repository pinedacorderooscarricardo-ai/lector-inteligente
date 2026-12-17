namespace Lector.Core.CodeAnalysis;

/// <summary>Reconocimiento de sentencias SQL y de su evidencia.</summary>
internal static class SqlStatementParser
{
    /// <summary>
    /// Reconoce sentencias SQL. 'WITH' solo inicia SQL cuando va seguido de otra
    /// sentencia SQL (WITH cte AS (...)); en Python abre un bloque. Es la ÚNICA
    /// definición de esta decisión: ControlFlowParser delega aquí.
    /// </summary>
    internal static ParsedStatement? TrySql(CodeStatementSpan span, IReadOnlyList<CodeToken> tokens,
        string? language)
    {
        if (tokens.Count == 0) return null;
        var first = tokens[0];
        if (first.IsWord("with"))
        {
            var asIndex = TokenSpan.FindIndex(tokens, t => t.IsWord("as"));
            var cte = asIndex > 1 && asIndex + 1 < tokens.Count && tokens[asIndex + 1].Is("(");
            var directSql = tokens.Count > 1 && CodeVocabulary.SqlStarters.Contains(tokens[1].Text);
            if (cte || directSql)
                return new ParsedStatement(span.Line, span.Text, "sql", tokens,
                    SqlText: span.Text.Trim().TrimEnd(';'));
        }

        if ((first.Kind is CodeTokenKind.Keyword or CodeTokenKind.Identifier) &&
            CodeVocabulary.SqlStarters.Contains(first.Text))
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
}
