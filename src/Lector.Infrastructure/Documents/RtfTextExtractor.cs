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
        var stack = new Stack<(bool Emit, int Uc)>();
        var emit = true;
        var unicodeSkip = 1;
        var index = 0;

        while (index < rtf.Length)
        {
            var current = rtf[index];
            switch (current)
            {
                case '{':
                    stack.Push((emit, unicodeSkip));
                    index++;
                    continue;
                case '}':
                    if (stack.Count > 0)
                        (emit, unicodeSkip) = stack.Pop();
                    index++;
                    continue;
                case '\r':
                case '\n':
                    index++;
                    continue;
                case '\\':
                    index = HandleEscape(rtf, index, ref emit, ref unicodeSkip, sb);
                    continue;
            }

            if (emit)
                sb.Append(current);
            index++;
        }

        return Normalize(sb.ToString());
    }

    private static int HandleEscape(string rtf, int index, ref bool emit, ref int unicodeSkip,
        BudgetStringBuilder sb)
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

        var negative = index < rtf.Length && rtf[index] == '-';
        if (negative) index++;
        var digitsStart = index;
        while (index < rtf.Length && char.IsDigit(rtf[index]))
            index++;
        var hasValue = index > digitsStart;
        // Los dígitos se parsean sin el signo y este se aplica una sola vez.
        var value = hasValue && int.TryParse(rtf[digitsStart..index], out var parsed)
            ? negative ? -parsed : parsed
            : 0;

        // '\ucN' define cuántos caracteres de reserva siguen a cada '\uN'.
        if (word.Equals("uc", StringComparison.OrdinalIgnoreCase) && hasValue)
        {
            unicodeSkip = Math.Max(0, value);
            if (index < rtf.Length && rtf[index] == ' ')
                index++;
            return index;
        }

        // '\uN?' → unidad UTF-16 con carácter de sustitución opcional. Se añade
        // como char para que los pares sustitutos (emoji) se recompongan solos.
        if (word.Equals("u", StringComparison.OrdinalIgnoreCase) && hasValue)
        {
            if (emit)
            {
                var code = value < 0 ? value + 65536 : value;
                if (code is >= 0 and <= 0xFFFF)
                    sb.Append((char)code);
            }

            // Un espacio tras '\uN' delimita el control word y no es reserva.
            if (index < rtf.Length && rtf[index] == ' ')
                index++;
            index = SkipFallback(rtf, index, unicodeSkip);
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

    /// <summary>
    /// Salta los caracteres de reserva que siguen a un <c>\uN</c>. Un escape
    /// <c>\'hh</c> cuenta como un solo carácter aunque ocupe cuatro posiciones.
    /// </summary>
    private static int SkipFallback(string rtf, int index, int count)
    {
        for (var i = 0; i < count && index < rtf.Length; i++)
        {
            if (rtf[index] == '\\')
            {
                if (index + 3 < rtf.Length && rtf[index + 1] == '\'' &&
                    Uri.IsHexDigit(rtf[index + 2]) && Uri.IsHexDigit(rtf[index + 3]))
                    index += 4;
                else if (index + 1 < rtf.Length)
                    index += 2;
                else
                    index++;
                continue;
            }

            index++;
        }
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
