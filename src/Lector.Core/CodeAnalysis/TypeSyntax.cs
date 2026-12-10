using System.Text;

namespace Lector.Core.CodeAnalysis;

/// <summary>Reconocimiento de tipos, modificadores y firmas.</summary>
internal static class TypeSyntax
{
    private static int SkipModifiers(IReadOnlyList<CodeToken> tokens, int start)
    {
        while (start < tokens.Count && tokens[start].Kind == CodeTokenKind.Keyword &&
               CodeVocabulary.ModifierWords.Contains(tokens[start].Text))
            start++;
        return start;
    }

    /// <summary>Salta atributos iniciales y modificadores: '[Required] public string'.</summary>
    internal static int SkipPrefix(IReadOnlyList<CodeToken> tokens, int start)
    {
        var current = SkipModifiers(tokens, start);
        while (current < tokens.Count && tokens[current].Is("["))
        {
            var close = TokenSpan.Matching(tokens, current, "[", "]");
            if (close < 0) break;
            current = SkipModifiers(tokens, close + 1);
        }
        return current;
    }

    /// <summary>Tipos formados solo por nombres, genéricos, punteros, arreglos y uniones.</summary>
    internal static bool TypeLike(IReadOnlyList<CodeToken> tokens)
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
    internal static string TypeText(IReadOnlyList<CodeToken> tokens)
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
    internal static int NameBeforeParen(IReadOnlyList<CodeToken> tokens, int open)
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
    internal static int FirstParameterParen(IReadOnlyList<CodeToken> tokens)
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

    /// <summary>Cuerpo de una flecha o de un método con expresión, sin el ';' final.</summary>
    internal static IReadOnlyList<CodeToken> BodyAfter(IReadOnlyList<CodeToken> tokens, int start)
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
    internal static string? FunctionReturnTypeAfter(IReadOnlyList<CodeToken> tokens, int start,
        string? language)
    {
        if (start >= tokens.Count) return null;

        var arrow = tokens[start].Is("->");
        var typed = language == "typescript" && tokens[start].Is(":");
        if (!arrow && !typed) return null;

        var end = TokenSpan.FindIndex(tokens, start + 1, t => t.Is("{") || t.Is(";") || t.Is("=>") || t.Is(":"));
        var typeTokens = TokenSpan.Slice(tokens, start + 1, end < 0 ? tokens.Count : end);
        return TypeLike(typeTokens) ? TypeText(typeTokens) : null;
    }
}
