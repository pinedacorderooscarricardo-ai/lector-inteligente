using System.Text;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Normalización final del texto RTF: recorta las líneas vacías iniciales/finales
/// y el espacio al final de cada línea en un solo recorrido (sin copiar arrays
/// por línea: un documento con miles de <c>\par</c> iniciales no debe degradar en
/// cuadrático). Los surrogados sin pareja que pueda dejar un <c>\uN</c> dañado se
/// sustituyen por U+FFFD para no entregar un string inválido al motor de voz.
/// </summary>
internal static class RtfTextNormalizer
{
    internal static string Normalize(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && text[start] == '\n')
            start++;
        while (end > start && text[end - 1] == '\n')
            end--;
        if (start >= end)
            return string.Empty;

        var sb = new StringBuilder(end - start);
        var lineStart = start;
        for (var i = start; i <= end; i++)
        {
            if (i != end && text[i] != '\n')
                continue;
            var lineEnd = i;
            while (lineEnd > lineStart && text[lineEnd - 1] is ' ' or '\t' or '\r')
                lineEnd--;
            sb.Append(text, lineStart, lineEnd - lineStart);
            if (i < end)
                sb.Append('\n');
            lineStart = i + 1;
        }

        return ReplaceLoneSurrogates(sb.ToString());
    }

    private static string ReplaceLoneSurrogates(string text)
    {
        var hasSurrogate = false;
        foreach (var c in text)
        {
            if (char.IsSurrogate(c))
            {
                hasSurrogate = true;
                break;
            }
        }
        if (!hasSurrogate)
            return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(text[++i]);
                }
                else
                {
                    sb.Append('\uFFFD');
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                sb.Append('\uFFFD');
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
