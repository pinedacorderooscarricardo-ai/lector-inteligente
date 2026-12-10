namespace Lector.Core.CodeAnalysis;

/// <summary>Limpieza del texto de un comentario para su narración.</summary>
internal static class CommentTextNormalizer
{
    internal static string CommentText(string text)
    {
        var value = text.Trim();
        // '///' antes que '//': si no, quedaba una '/' y las etiquetas XML de
        // documentación («<summary>») se oían sin limpiar.
        var isDocComment = value.StartsWith("///", StringComparison.Ordinal);
        foreach (var marker in new[] { "///", "//", "/*", "<!--", "--", "#", "\"\"\"", "'''" })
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
            .Select(l => (l.Trim().TrimStart('*').Trim().TrimStart('/').Trim()))
            .Where(l => l.Length > 0);
        var joined = string.Join(" ", lines).Trim();
        if (!isDocComment)
            return joined;
        // Etiquetas XML de documentación («<summary>», «</summary>»): fuera,
        // queda solo el texto que el autor escribió para quien escucha.
        var sb = new System.Text.StringBuilder(joined.Length);
        var inTag = false;
        foreach (var c in joined)
        {
            if (c == '<') inTag = true;
            else if (c == '>') inTag = false;
            else if (!inTag) sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
