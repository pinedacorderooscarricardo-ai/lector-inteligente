using System.Globalization;
using System.Text;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>
/// Primitivas de lectura de la sintaxis de objetos PDF: localización de claves,
/// referencias "N G R", diccionarios "«…»" anidados, nombres y enteros. Operan
/// sobre el texto Latin-1 del documento y no interpretan nada: solo delimitan.
/// </summary>
internal static class PdfDictionaryReader
{
    internal static int? FindReference(string dictionary, string key)
    {
        var index = FindKey(dictionary, key);
        if (index < 0)
            return null;

        index += key.Length;
        return TryReadReference(dictionary, ref index, out var number) ? number : null;
    }

    internal static int FindKey(string text, string key)
    {
        var position = 0;
        while (position < text.Length)
        {
            var index = text.IndexOf(key, position, StringComparison.Ordinal);
            if (index < 0)
                return -1;
            if (IsKeywordAt(text, index, key))
                return index;
            position = index + 1;
        }
        return -1;
    }

    internal static bool TryGetInt(string dictionary, string key, out int value)
    {
        value = 0;
        var index = FindKey(dictionary, key);
        if (index < 0)
            return false;
        index += key.Length;
        return TryReadInt(dictionary, ref index, out value);
    }

    internal static bool TryReadInt(string text, ref int index, out int value)
    {
        value = 0;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;

        var start = index;
        if (index < text.Length && text[index] == '-')
            index++;
        var digits = index;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
            index++;
        if (index == digits)
            return false;

        return int.TryParse(text[start..index], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryReadReference(string text, ref int index, out int number)
    {
        number = 0;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;

        var start = index;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
            index++;
        if (index == start || !int.TryParse(text[start..index], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out number))
            return false;

        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        var generationStart = index;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
            index++;
        if (index == generationStart)
            return false;

        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        if (index >= text.Length || text[index] != 'R')
            return false;

        index++;
        return true;
    }

    internal static bool TryReadDictionary(string text, int start, out string dictionary,
        out int end)
    {
        dictionary = string.Empty;
        end = start;
        if (start + 1 >= text.Length || text[start] != '<' || text[start + 1] != '<')
            return false;

        var depth = 0;
        var index = start;
        while (index < text.Length)
        {
            if (text[index] == '<' && index + 1 < text.Length && text[index + 1] == '<')
            {
                depth++;
                index += 2;
                continue;
            }
            if (text[index] == '>' && index + 1 < text.Length && text[index + 1] == '>')
            {
                depth--;
                index += 2;
                if (depth == 0)
                {
                    dictionary = text[start..index];
                    end = index;
                    return true;
                }
                continue;
            }
            if (text[index] == '(')
            {
                index = SkipLiteralString(text, index);
                continue;
            }
            if (text[index] == '<')
            {
                index++;
                while (index < text.Length && text[index] != '>')
                    index++;
                if (index < text.Length)
                    index++;
                continue;
            }
            index++;
        }

        return false;
    }

    private static int SkipLiteralString(string text, int index)
    {
        var depth = 1;
        var i = index + 1;
        while (i < text.Length && depth > 0)
        {
            var c = text[i++];
            if (c == '\\' && i < text.Length)
            {
                i++;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') depth--;
        }
        return i;
    }

    internal static string ReadName(string text, ref int index)
    {
        if (index >= text.Length || text[index] != '/')
            return string.Empty;

        var sb = new StringBuilder("/");
        index++;
        while (index < text.Length && !IsDelimiter(text[index]))
        {
            if (text[index] == '#' && index + 2 < text.Length &&
                Uri.IsHexDigit(text[index + 1]) && Uri.IsHexDigit(text[index + 2]))
            {
                sb.Append((char)Convert.ToByte(text.Substring(index + 1, 2), 16));
                index += 3;
            }
            else
            {
                sb.Append(text[index]);
                index++;
            }
        }
        return sb.ToString();
    }

    internal static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    internal static bool IsKeywordAt(string text, int index, string keyword)
    {
        if (index < 0 || index + keyword.Length > text.Length)
            return false;
        if (!text.AsSpan(index, keyword.Length).SequenceEqual(keyword))
            return false;
        if (index > 0 && !IsDelimiter(text[index - 1]))
            return false;

        var after = index + keyword.Length;
        return after >= text.Length || IsDelimiter(text[after]);
    }

    internal static int FindKeyword(string text, string keyword, int start, int end)
    {
        var position = start;
        while (position < end)
        {
            var index = text.IndexOf(keyword, position, end - position,
                StringComparison.Ordinal);
            if (index < 0)
                return -1;
            if (IsKeywordAt(text, index, keyword))
                return index;
            position = index + 1;
        }
        return -1;
    }

    internal static string TrimTrailingEol(string value)
    {
        var end = value.Length;
        while (end > 0 && value[end - 1] is '\r' or '\n')
            end--;
        return value[..end];
    }

    internal static bool IsDelimiter(char c) =>
        char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or
            '{' or '}' or '/' or '%';
}
