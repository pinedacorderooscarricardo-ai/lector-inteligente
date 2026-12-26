using System.Text;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>
/// Lectores de tokens de un flujo de contenido PDF: arrays de TJ, cadenas
/// literales, hexadecimales, nombres, números y operadores de texto. Cada lector
/// avanza el índice solo cuando reconoce el token; un flujo malformado nunca
/// reescanea el mismo tramo (protección ReDoS).
/// </summary>
internal static class PdfContentLexer
{
    private static readonly string[] Operators =
        { "Tj", "Td", "TD", "Tm", "T*", "'", "\"", "Tf" };

    internal static bool TryReadArray(string text, ref int index, out string inner)
    {
        inner = string.Empty;
        var i = index + 1;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i += 2; continue; }
            if (text[i] == ']') break;
            i++;
        }
        if (i >= text.Length)
        {
            // Delimitador sin cerrar: avanzar hasta el final para no reescanear
            // el mismo tramo en cada iteración (ReDoS con flujos malformados).
            index = i;
            return false;
        }

        var after = i + 1;
        while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
        if (!text.AsSpan(after).StartsWith("TJ", StringComparison.Ordinal))
        {
            index = after;
            return false;
        }

        inner = text[(index + 1)..i];
        index = after + 2;
        return true;
    }

    internal static bool TryReadString(string text, ref int index, out string inner)
    {
        inner = string.Empty;
        var i = index + 1;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i += 2; continue; }
            if (text[i] == ')') break;
            i++;
        }
        if (i >= text.Length)
        {
            // Cadena sin ')' de cierre: no volver a empezar en cada carácter.
            index = i;
            return false;
        }

        inner = text[(index + 1)..i];
        index = i + 1;
        return true;
    }

    internal static bool TryReadHex(string text, ref int index, out string inner)
    {
        inner = string.Empty;
        var i = index + 1;
        while (i < text.Length && (Uri.IsHexDigit(text[i]) || char.IsWhiteSpace(text[i]))) i++;
        if (i == index + 1 || i >= text.Length || text[i] != '>')
        {
            index = i;
            return false;
        }

        inner = text[(index + 1)..i];
        index = i + 1;
        return true;
    }

    internal static bool TryReadName(string text, ref int index, out string name)
    {
        name = string.Empty;
        if (text[index] != '/') return false;

        var sb = new StringBuilder("/");
        var i = index + 1;
        while (i < text.Length && !PdfDictionaryReader.IsDelimiter(text[i]))
        {
            if (text[i] == '#' && i + 2 < text.Length &&
                Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
            {
                sb.Append((char)Convert.ToByte(text.Substring(i + 1, 2), 16));
                i += 3;
            }
            else
            {
                sb.Append(text[i]);
                i++;
            }
        }

        name = sb.ToString();
        index = i;
        return true;
    }

    internal static bool TryReadNumber(string text, ref int index, out string number)
    {
        number = string.Empty;
        var i = index;
        if (text[i] == '-') i++;
        var digitsStart = i;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i == digitsStart) return false;
        if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
        {
            i += 2;
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        }

        number = text[index..i];
        index = i;
        return true;
    }

    internal static bool TryReadOperator(string text, ref int index, out string op)
    {
        foreach (var candidate in Operators)
        {
            if (!text.AsSpan(index).StartsWith(candidate, StringComparison.Ordinal)) continue;
            op = candidate;
            index += candidate.Length;
            return true;
        }
        op = string.Empty;
        return false;
    }
}
