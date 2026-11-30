using System.Text;

namespace Lector.Core.TextProcessing;

/// <summary>Normalización compartida del espacio en blanco en el texto narrado.</summary>
public static class TextNormalization
{
    /// <summary>
    /// Colapsa cualquier secuencia de espacios en blanco en un único espacio y
    /// recorta los extremos. No conserva saltos de línea: la narración es hablada.
    /// </summary>
    public static string CollapseWhitespace(string text)
    {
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
}
