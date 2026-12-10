using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Extractor de texto PDF sin dependencias externas. Cubre flujos de texto con
/// codificación FlateDecode y operadores Tj/TJ/'/": los formatos habituales generados
/// por editores de texto. También interpreta mapas /ToUnicode (bfchar/bfrange) para
/// fuentes Type0 con códigos de uno o dos bytes. No reconoce PDFs escaneados
/// (imágenes) ni cifrados: en ese caso devuelve una cadena vacía y el importador lo
/// indica al usuario.
/// </summary>
internal static partial class PdfTextExtractor
{
    // Alineado con el límite del documento en disco: un stream no puede amplificar
    // más que el propio archivo, y el presupuesto global acota el agregado.
    private const long MaxDecompressedBytes = 50L * 1024 * 1024;
    private const string UnsupportedCmap =
        "El PDF usa fuentes Type0/CMap sin un mapa Unicode (/ToUnicode) utilizable";
    private static readonly string[] Operators =
        { "Tj", "Td", "TD", "Tm", "T*", "'", "\"", "Tf" };

    public static string Extract(byte[] pdf, ImportBudget budget, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var raw = Encoding.Latin1.GetString(pdf);
        var fontMaps = BuildFontMaps(raw);
        var sb = new BudgetStringBuilder(budget);
        foreach (var (objectNumber, stream, dict) in EnumerateStreams(raw, pdf))
        {
            ct.ThrowIfCancellationRequested();
            if (objectNumber is int number && fontMaps.CMapObjects.Contains(number))
                continue;
            if (NonContentStreamPattern().IsMatch(dict))
                continue;

            byte[] data = stream;
            if (dict.Contains("FlateDecode", StringComparison.OrdinalIgnoreCase))
            {
                try { data = Inflate(stream); }
                catch (InvalidDataException) { continue; }
            }

            var text = ConvertToText(data);
            // Un CMap no es contenido de página; si no se pudo identificar por
            // número de objeto, su texto no debe narrarse.
            if (text.Contains("begincmap", StringComparison.Ordinal) ||
                text.Contains("CIDInit", StringComparison.Ordinal))
                continue;

            ParseContent(text, sb, fontMaps.ByResource, ct);
        }
        return Normalize(sb.ToString());
    }

    private static IEnumerable<(int? ObjectNumber, byte[] Data, string Dict)> EnumerateStreams(
        string latin, byte[] pdf)
    {
        var position = 0;
        while (position < latin.Length)
        {
            var start = latin.IndexOf("stream", position, StringComparison.Ordinal);
            if (start < 0) yield break;

            // El filtro puede estar en un diccionario anidado: hay que buscar desde
            // el 'obj' que abre el objeto, no solo desde el último '<<'.
            var objStart = latin.LastIndexOf("obj", start, StringComparison.Ordinal);
            var dict = objStart >= 0 ? latin[(objStart + 3)..start] : latin[..start];
            var objectNumber = TryReadObjectNumber(latin, objStart);

            var dataStart = start + "stream".Length;
            if (dataStart < latin.Length && latin[dataStart] == '\r') dataStart++;
            if (dataStart < latin.Length && latin[dataStart] == '\n') dataStart++;

            var end = latin.IndexOf("endstream", dataStart, StringComparison.Ordinal);
            if (end < 0) yield break;

            var length = end - dataStart;
            while (length > 0 && (pdf[dataStart + length - 1] == (byte)'\r' ||
                                  pdf[dataStart + length - 1] == (byte)'\n'))
                length--;

            if (length > 0)
                yield return (objectNumber, pdf.AsSpan(dataStart, length).ToArray(), dict);

            position = end + "endstream".Length;
        }
    }

    /// <summary>Lee el número de objeto que precede a la palabra "obj".</summary>
    private static int? TryReadObjectNumber(string latin, int objIndex)
    {
        if (objIndex < 0) return null;

        var i = objIndex - 1;
        while (i >= 0 && char.IsWhiteSpace(latin[i])) i--;
        var generationEnd = i + 1;
        while (i >= 0 && char.IsAsciiDigit(latin[i])) i--;
        if (i == generationEnd - 1) return null;

        while (i >= 0 && char.IsWhiteSpace(latin[i])) i--;
        var numberEnd = i + 1;
        while (i >= 0 && char.IsAsciiDigit(latin[i])) i--;
        if (i == numberEnd - 1) return null;

        return int.TryParse(latin[(i + 1)..numberEnd], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81_920];
        long total = 0;
        while (true)
        {
            var read = zlib.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            total += read;
            if (total > MaxDecompressedBytes)
                throw new InvalidDataException("El flujo comprimido supera el límite de descompresión.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string ConvertToText(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        return Encoding.Latin1.GetString(data);
    }

    private static void ParseContent(string content, BudgetStringBuilder sb,
        IReadOnlyDictionary<string, PdfCMap> fontMaps, CancellationToken ct)
    {
        // Escaneo manual en lugar de regex: los cuantificadores ambiguos de
        // '[' ... ']' y '(' ... ')' tenían backtracking cuadrático con flujos
        // malformados (ReDoS con un PDF pequeño y comprimido).
        string? selectedFont = null;
        PdfCMap? currentMap = null;
        foreach (var (kind, value) in ScanContent(content))
        {
            ct.ThrowIfCancellationRequested();
            switch (kind)
            {
                case "name":
                    selectedFont = value;
                    break;
                case "op" when value == "Tf":
                    currentMap = selectedFont is not null &&
                                 fontMaps.TryGetValue(selectedFont, out var map)
                        ? map
                        : null;
                    break;
                case "tj":
                    ParseTjArray(value, sb, currentMap);
                    break;
                case "str":
                    AppendPdfString(value, sb, currentMap);
                    break;
                case "hex":
                    AppendPdfHex(value, sb, currentMap);
                    break;
                case "op" when value is "Td" or "TD" or "Tm" or "T*" or "'" or "\"":
                    if (sb.Length > 0 && sb[^1] != '\n')
                        sb.Append("\n");
                    break;
            }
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
            if (content[i] == '[' && TryReadArray(content, ref i, out var array))
            {
                yield return ("tj", array);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '(' && TryReadString(content, ref i, out var str))
            {
                yield return ("str", str);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '<' && TryReadHex(content, ref i, out var hex))
            {
                yield return ("hex", hex);
                continue;
            }
            if (i >= content.Length) break;
            if (content[i] == '/' && TryReadName(content, ref i, out var name))
            {
                yield return ("name", name);
                continue;
            }
            if (i >= content.Length) break;
            if (TryReadOperator(content, ref i, out var op))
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
            if (raw[i] == '(' && TryReadString(raw, ref i, out var str))
            {
                yield return ("str", str);
                continue;
            }
            if (i >= raw.Length) break;
            if (raw[i] == '<' && TryReadHex(raw, ref i, out var hex))
            {
                yield return ("hex", hex);
                continue;
            }
            if ((raw[i] == '-' || char.IsAsciiDigit(raw[i])) && TryReadNumber(raw, ref i, out var num))
            {
                yield return ("num", num);
                continue;
            }
            i++;
        }
    }

    private static bool TryReadArray(string text, ref int index, out string inner)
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

    private static bool TryReadString(string text, ref int index, out string inner)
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

    private static bool TryReadHex(string text, ref int index, out string inner)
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

    private static bool TryReadName(string text, ref int index, out string name)
    {
        name = string.Empty;
        if (text[index] != '/') return false;

        var sb = new StringBuilder("/");
        var i = index + 1;
        while (i < text.Length && !IsDelimiter(text[i]))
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

    private static bool IsDelimiter(char c) =>
        char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or
            '{' or '}' or '/' or '%';

    private static bool TryReadNumber(string text, ref int index, out string number)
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

    private static bool TryReadOperator(string text, ref int index, out string op)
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

    private static void AppendPdfHex(string rawHex, BudgetStringBuilder sb, PdfCMap? cmap)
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

    private static void AppendPdfString(string raw, BudgetStringBuilder sb, PdfCMap? cmap)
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

    private static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n').Select(l => l.Trim()).ToArray();
        return string.Join("\n", lines.Where(l => l.Length > 0));
    }

    [GeneratedRegex(@"/Subtype\s*/Image|/Length1\b|/Type\s*/XRef|/Type\s*/ObjStm",
        RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex NonContentStreamPattern();

    [GeneratedRegex(@"/Subtype\s*/Type0\b", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex Type0Pattern();
}
