namespace Lector.Core.CodeAnalysis;

/// <summary>Utilidades puras sobre secuencias de tokens (cortes, búsqueda y equilibrio).</summary>
internal static class TokenSpan
{
    internal static IReadOnlyList<CodeToken> Slice(IReadOnlyList<CodeToken> tokens, int start, int end)
    {
        start = Math.Clamp(start, 0, tokens.Count);
        end = Math.Clamp(end, start, tokens.Count);
        if (start == end) return Array.Empty<CodeToken>();
        var slice = new CodeToken[end - start];
        for (var i = 0; i < slice.Length; i++)
            slice[i] = tokens[start + i];
        return slice;
    }

    internal static int FindIndex(IReadOnlyList<CodeToken> tokens, Func<CodeToken, bool> predicate) =>
        FindIndex(tokens, 0, predicate);

    internal static int FindIndex(IReadOnlyList<CodeToken> tokens, int start, Func<CodeToken, bool> predicate)
    {
        for (var i = start; i < tokens.Count; i++)
            if (predicate(tokens[i])) return i;
        return -1;
    }

    internal static int FindLastIndex(IReadOnlyList<CodeToken> tokens, int end,
        Func<CodeToken, bool> predicate)
    {
        for (var i = Math.Min(end - 1, tokens.Count - 1); i >= 0; i--)
            if (predicate(tokens[i])) return i;
        return -1;
    }

    internal static int Matching(IReadOnlyList<CodeToken> tokens, int open, string left, string right)
    {
        if (open < 0 || open >= tokens.Count) return -1;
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

    internal static List<IReadOnlyList<CodeToken>> SplitParts(IReadOnlyList<CodeToken> tokens, string separator,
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

    /// <summary>Profundidad de paréntesis/corchetes/llaves en una posición.</summary>
    internal static int DepthAt(IReadOnlyList<CodeToken> tokens, int index)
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

    /// <summary>Coma de nivel superior (fuera de (), [] y &lt;&gt;) en un fragmento.</summary>
    internal static bool HasTopLevelComma(IReadOnlyList<CodeToken> tokens)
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

    /// <summary>¿Es un operador de asignación (incluidos compuestos)? Única definición para los parsers.</summary>
    internal static bool IsAssignmentOperator(CodeToken token) =>
        token.Kind == CodeTokenKind.Operator && CodeVocabulary.AssignmentOperators.Contains(token.Text);

    /// <summary>
    /// Prefijo hasta el primer token cuyo texto esté en <paramref name="stops"/>
    /// (sin el terminador). Centraliza el patrón Slice+TakeWhile repetido en
    /// los parsers para que el corte sea siempre el mismo.
    /// </summary>
    internal static IReadOnlyList<CodeToken> TakeUntil(IReadOnlyList<CodeToken> tokens, params string[] stops)
    {
        var end = tokens.Count;
        for (var i = 0; i < tokens.Count; i++)
        {
            var isStop = false;
            foreach (var stop in stops)
                if (tokens[i].Is(stop)) { isStop = true; break; }
            if (isStop) { end = i; break; }
        }
        return Slice(tokens, 0, end);
    }

    /// <summary>
    /// Índice del primer <paramref name="separator"/> en el nivel superior
    /// (fuera de (), [] y {}), o -1. Misma noción de profundidad que
    /// <see cref="DepthAt"/>; antes cada parser la reimplementaba a mano.
    /// </summary>
    internal static int FirstTopLevelIndex(IReadOnlyList<CodeToken> tokens, string separator)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("[") || tokens[i].Is("{")) depth++;
            else if (tokens[i].Is(")") || tokens[i].Is("]") || tokens[i].Is("}"))
                depth = Math.Max(0, depth - 1);
            else if (depth == 0 && tokens[i].Is(separator)) return i;
        }
        return -1;
    }

    internal static string? LastIdentifier(IReadOnlyList<CodeToken> tokens)
    {
        // En posición de nombre también vale una palabra reservada: un
        // parámetro JS llamado 'string' o 'type' no debe perderse.
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword) return tokens[i].Text;
        return null;
    }

    internal static IReadOnlyList<CodeToken> ConditionTokens(IReadOnlyList<CodeToken> tokens, int start)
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

    internal static string TextBetween(CodeStatementSpan span, CodeToken from, CodeToken to)
    {
        if (span.Tokens.Count == 0) return string.Empty;
        var start = Math.Clamp(from.End - span.Tokens[0].Start, 0, span.Text.Length);
        var end = Math.Clamp(to.Start - span.Tokens[0].Start, start, span.Text.Length);
        return span.Text[start..end];
    }

    internal static string Join(IReadOnlyList<CodeToken> tokens) => string.Concat(tokens.Select(t => t.Text));

    internal static string JoinSpaced(IReadOnlyList<CodeToken> tokens) =>
        string.Join(" ", tokens.Select(t => t.Text));
}
