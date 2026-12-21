using System.Text;

namespace Lector.Core.TextProcessing;

/// <summary>Normalización compartida del espacio en blanco en el texto narrado.</summary>
public static class TextNormalization
{
    /// <summary>
    /// Colapsa cualquier secuencia de espacios en blanco en un único espacio y
    /// recorta los extremos. No conserva saltos de línea: la narración es hablada.
    /// Si el texto ya está colapsado devuelve la misma instancia: es el caso
    /// habitual, porque los procesadores encadenan varias normalizaciones.
    /// </summary>
    public static string CollapseWhitespace(string text)
    {
        if (IsCollapsed(text))
            return text;

        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// ¿<see cref="CollapseWhitespace"/> devolvería el texto tal cual? Solo si todos
    /// los espacios son simples, interiores y no hay otro espacio en blanco.
    /// </summary>
    private static bool IsCollapsed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == ' ')
            {
                if (i == 0 || i == text.Length - 1 || text[i - 1] == ' ')
                    return false;
            }
            else if (char.IsWhiteSpace(c))
            {
                return false;
            }
        }
        return true;
    }
}
