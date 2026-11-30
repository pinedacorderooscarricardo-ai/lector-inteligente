namespace Lector.Infrastructure.Documents;

/// <summary>Extrae el texto legible de un documento RTF sin modificar el archivo original.</summary>
internal static class RtfTextExtractor
{
    private static readonly HashSet<string> IgnoredDestinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer",
        "listtable", "listoverridetable", "generator", "rsidtbl", "themedata", "xmlnstbl"
    };

    public static string Extract(string rtf, ImportBudget budget)
    {
        var sb = new BudgetStringBuilder(budget, rtf.Length / 2);
        var stack = new Stack<bool>();
        var emit = true;
        var index = 0;

        while (index < rtf.Length)
        {
            var current = rtf[index];
            switch (current)
            {
                case '{':
                    stack.Push(emit);
                    index++;
                    continue;
                case '}':
                    emit = stack.Count > 0 ? stack.Pop() : true;
                    index++;
                    continue;
                case '\r':
                case '\n':
                    index++;
                    continue;
                case '\\':
                    index = HandleEscape(rtf, index, ref emit, sb);
                    continue;
            }

            if (emit)
                sb.Append(current);
            index++;
        }

        return Normalize(sb.ToString());
    }

    private static int HandleEscape(string rtf, int index, ref bool emit, BudgetStringBuilder sb)
    {
        index++; // consume '\'
        if (index >= rtf.Length)
            return index;

        var next = rtf[index];

        if (next == '*')
        {
            // Destino que debe ignorarse: \*\fonttbl, \*\pict, etc.
            emit = false;
            return index + 1;
        }

        if (next == '\'' && index + 2 < rtf.Length &&
            Uri.IsHexDigit(rtf[index + 1]) && Uri.IsHexDigit(rtf[index + 2]))
        {
            var byteValue = Convert.ToByte(rtf.Substring(index + 1, 2), 16);
            if (emit)
                sb.Append((char)byteValue);
            return index + 3;
        }

        if (!char.IsLetter(next))
        {
            if (emit && next != '\r' && next != '\n')
                sb.Append(next);
            return index + 1;
        }

        var start = index;
        while (index < rtf.Length && char.IsLetter(rtf[index]))
            index++;
        var word = rtf[start..index];

        var valueStart = index;
        var negative = index < rtf.Length && rtf[index] == '-';
        if (negative) index++;
        while (index < rtf.Length && char.IsDigit(rtf[index]))
            index++;
        var hasValue = index > valueStart;
        var value = hasValue && int.TryParse(rtf[valueStart..index], out var parsed)
            ? negative ? -parsed : parsed
            : 0;

        // '\uN?' → carácter Unicode con carácter de sustitución opcional.
        if (word.Equals("u", StringComparison.OrdinalIgnoreCase) && hasValue)
        {
            if (emit)
            {
                var code = value < 0 ? value + 65536 : value;
                if (code is >= 0 and <= 0x10FFFF)
                    sb.Append(char.ConvertFromUtf32(code));
            }
            if (index < rtf.Length && rtf[index] == '?')
                index++;
            return index;
        }

        if (IgnoredDestinations.Contains(word))
        {
            emit = false;
            return index;
        }

        if (emit)
        {
            if (word.Equals("par", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("line", StringComparison.OrdinalIgnoreCase))
                sb.Append('\n');
            else if (word.Equals("tab", StringComparison.OrdinalIgnoreCase))
                sb.Append('\t');
            else if (word.Equals("emdash", StringComparison.OrdinalIgnoreCase))
                sb.Append('—');
            else if (word.Equals("endash", StringComparison.OrdinalIgnoreCase))
                sb.Append('–');
        }

        // Un espacio después del control word es solo delimitador, no contenido.
        if (index < rtf.Length && rtf[index] == ' ')
            index++;
        return index;
    }

    private static string Normalize(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd()).ToArray();
        while (lines.Length > 0 && lines[0].Length == 0) lines = lines[1..];
        while (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        return string.Join("\n", lines);
    }
}
