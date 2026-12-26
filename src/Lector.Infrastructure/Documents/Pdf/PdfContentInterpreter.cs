using System.Globalization;
using System.Text;
using Lector.Core;
using Lector.Infrastructure.Documents;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>
/// Interpreta los operadores de texto de un flujo de contenido (Tj, TJ, ' y ")
/// y emite el texto que muestran sobre un <see cref="BudgetStringBuilder"/>. Una
/// cadena que es dato de otro operador (o de una imagen en línea) no produce
/// texto falso: cada operador consume sus operandos y solo estos cuatro narran.
/// </summary>
internal static class PdfContentInterpreter
{
    internal static void ParseContent(string content, BudgetStringBuilder sb,
        Dictionary<string, PdfCMap?> fontMaps, CancellationToken ct)
    {
        // Escaneo manual en lugar de regex: los cuantificadores ambiguos de
        // '[' ... ']' y '(' ... ')' tenían backtracking cuadrático con flujos
        // malformados (ReDoS con un PDF pequeño y comprimido).
        // Máquina de estados de operandos: cada operador consume los suyos y solo
        // se narra el texto que muestran Tj, TJ, ' y "; una cadena que es dato de
        // otro operador (o de una imagen en línea) no produce texto falso.
        string? selectedFont = null;
        PdfCMap? currentMap = null;
        string? lastString = null;
        string? lastHex = null;
        string? lastName = null;

        foreach (var (kind, value) in ScanContent(content))
        {
            ct.ThrowIfCancellationRequested();

            if (kind != "op")
            {
                // Último operando de cada tipo: el operador de texto solo usa el suyo.
                switch (kind)
                {
                    case "name": lastName = value; break;
                    case "str": lastString = value; break;
                    case "hex": lastHex = value; break;
                    // El array TJ ya se validó (le sigue TJ) al leerlo: se narra aquí.
                    case "tj": ParseTjArray(value, sb, currentMap); break;
                }
                continue;
            }

            switch (value)
            {
                case "Tf":
                    selectedFont = lastName;
                    currentMap = selectedFont is not null &&
                                 fontMaps.TryGetValue(selectedFont, out var map)
                        ? map
                        : null;
                    break;
                case "Tj":
                    if (lastString is not null)
                        AppendPdfString(lastString, sb, currentMap);
                    else if (lastHex is not null)
                        AppendPdfHex(lastHex, sb, currentMap);
                    break;
                case "'" or "\"":
                    if (lastString is not null)
                        AppendPdfString(lastString, sb, currentMap);
                    else if (lastHex is not null)
                        AppendPdfHex(lastHex, sb, currentMap);
                    if (sb.Length > 0 && sb[^1] != '\n')
                        sb.Append("\n");
                    break;
                case "Td" or "TD" or "Tm" or "T*":
                    if (sb.Length > 0 && sb[^1] != '\n')
                        sb.Append("\n");
                    break;
            }

            // Todo operador consume sus operandos.
            lastString = lastHex = lastName = null;
        }
    }

    /// <summary>Los números de un array TJ son kerning: uno muy negativo separa palabras.</summary>
    private static void ParseTjArray(string raw, BudgetStringBuilder sb, PdfCMap? cmap)
    {
        foreach (var (kind, value) in ScanTjItems(raw))
        {
            if (kind == "str")
                AppendPdfString(value, sb, cmap);
            else if (kind == "hex")
                AppendPdfHex(value, sb, cmap);
            else if (kind == "num" &&
                     double.TryParse(value, NumberStyles.Float,
                         CultureInfo.InvariantCulture, out var kern) &&
                     kern < -200)
            {
                if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n')
                    sb.Append(" ");
            }
        }
    }

    private static IEnumerable<(string Kind, string Value)> ScanContent(string content)
    {
        for (var i = 0; i < content.Length;)
        {
            if (char.IsWhiteSpace(content[i]))
            {
                i++;
                continue;
            }
            if (content[i] == '%')
            {
                // Comentario PDF: hasta el final de la línea. Su texto no es contenido.
                while (i < content.Length && content[i] is not ('\r' or '\n'))
                    i++;
                continue;
            }
            if (content[i] == '[' && PdfContentLexer.TryReadArray(content, ref i, out var array))
            {
                yield return ("tj", array);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '(' && PdfContentLexer.TryReadString(content, ref i, out var str))
            {
                yield return ("str", str);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '<' && PdfContentLexer.TryReadHex(content, ref i, out var hex))
            {
                yield return ("hex", hex);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '/' && PdfContentLexer.TryReadName(content, ref i, out var name))
            {
                yield return ("name", name);
                continue;
            }
            if (i >= content.Length) break;
            if (PdfDictionaryReader.IsKeywordAt(content, i, "BI"))
            {
                // Imagen en línea: los datos binarios entre ID y EI no son contenido.
                SkipInlineImage(content, ref i);
                continue;
            }
            if (PdfContentLexer.TryReadOperator(content, ref i, out var op))
            {
                yield return ("op", op);
                continue;
            }
            i++;
        }
    }

    private static IEnumerable<(string Kind, string Value)> ScanTjItems(string raw)
    {
        for (var i = 0; i < raw.Length;)
        {
            if (raw[i] == '(' && PdfContentLexer.TryReadString(raw, ref i, out var str))
            {
                yield return ("str", str);
                continue;
            }
            if (i >= raw.Length) break;
            if (raw[i] == '<' && PdfContentLexer.TryReadHex(raw, ref i, out var hex))
            {
                yield return ("hex", hex);
                continue;
            }
            if ((raw[i] == '-' || char.IsAsciiDigit(raw[i])) && PdfContentLexer.TryReadNumber(raw, ref i, out var num))
            {
                yield return ("num", num);
                continue;
            }
            i++;
        }
    }

    /// <summary>
    /// Salta una imagen en línea (BI … ID datos EI): los bytes binarios de la
    /// imagen podían contener secuencias con forma de cadena u operador y
    /// narrarse como texto. EI debe estar delimitado por espacios en blanco.
    /// </summary>
    private static void SkipInlineImage(string text, ref int index)
    {
        var id = PdfDictionaryReader.FindKeyword(text, "ID", index + 2, text.Length);
        if (id < 0)
        {
            index = text.Length;
            return;
        }

        // Tras ID hay exactamente un byte de espacio en blanco y después los datos.
        var dataStart = Math.Min(id + 3, text.Length);
        var search = dataStart;
        while (search < text.Length)
        {
            var ei = PdfDictionaryReader.FindKeyword(text, "EI", search, text.Length);
            if (ei < 0)
                break;
            var endsBefore = ei > dataStart && char.IsWhiteSpace(text[ei - 1]);
            var endsAfter = ei + 2 >= text.Length || char.IsWhiteSpace(text[ei + 2]);
            if (endsBefore && endsAfter)
            {
                index = ei + 2;
                return;
            }
            search = ei + 2;
        }
        index = text.Length;
    }

    internal static void AppendPdfHex(string rawHex, BudgetStringBuilder sb, PdfCMap? cmap)
    {
        var hex = new string(rawHex.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length < 2)
            return;
        if ((hex.Length & 1) != 0)
            hex += "0";

        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);

        if (cmap is not null)
        {
            sb.Append(cmap.Decode(bytes));
            return;
        }

        sb.Append(Encoding.Latin1.GetString(bytes));
    }

    internal static void AppendPdfString(string raw, BudgetStringBuilder sb, PdfCMap? cmap)
    {
        var bytes = new List<byte>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                var next = raw[++i];
                switch (next)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    default:
                        if (next is >= '0' and <= '7')
                        {
                            var octal = new StringBuilder().Append(next);
                            while (octal.Length < 3 && i + 1 < raw.Length && raw[i + 1] is >= '0' and <= '7')
                                octal.Append(raw[++i]);
                            bytes.Add((byte)(Convert.ToInt32(octal.ToString(), 8) & 0xFF));
                        }
                        else
                        {
                            bytes.Add((byte)next);
                        }
                        break;
                }
            }
            else
            {
                bytes.Add((byte)raw[i]);
            }
        }

        if (cmap is not null)
        {
            sb.Append(cmap.Decode(bytes.ToArray()));
            return;
        }

        if (bytes.Count >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            sb.Append(Encoding.BigEndianUnicode.GetString(bytes.ToArray(), 2, bytes.Count - 2));
        else
            sb.Append(Encoding.Latin1.GetString(bytes.ToArray()));
    }
}
