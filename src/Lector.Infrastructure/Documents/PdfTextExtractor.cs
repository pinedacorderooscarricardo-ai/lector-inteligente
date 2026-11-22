using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Extractor de texto PDF sin dependencias externas. Cubre flujos de texto con
/// codificación FlateDecode y operadores Tj/TJ/'/: los formatos habituales generados
/// por editores de texto. No reconoce PDFs escaneados (imágenes) ni cifrados: en ese
/// caso devuelve una cadena vacía y el importador lo indica al usuario.
/// </summary>
internal static partial class PdfTextExtractor
{
    public static string Extract(byte[] pdf)
    {
        var sb = new StringBuilder();
        foreach (var (stream, filter) in EnumerateStreams(pdf))
        {
            if (filter.Contains("DCTDecode", StringComparison.OrdinalIgnoreCase) ||
                filter.Contains("JPXDecode", StringComparison.OrdinalIgnoreCase) ||
                filter.Contains("CCITTFaxDecode", StringComparison.OrdinalIgnoreCase))
                continue; // imágenes: no contienen texto extraíble

            byte[] data = stream;
            if (filter.Contains("FlateDecode", StringComparison.OrdinalIgnoreCase))
            {
                try { data = Inflate(stream); }
                catch (InvalidDataException) { continue; }
            }

            ParseContent(ConvertToText(data), sb);
        }
        return Normalize(sb.ToString());
    }

    private static IEnumerable<(byte[] Data, string Filter)> EnumerateStreams(byte[] pdf)
    {
        var latin = Encoding.Latin1.GetString(pdf);
        var position = 0;
        while (position < latin.Length)
        {
            var start = latin.IndexOf("stream", position, StringComparison.Ordinal);
            if (start < 0) yield break;

            var dictStart = latin.LastIndexOf("<<", start, StringComparison.Ordinal);
            var filter = dictStart >= 0 ? latin[dictStart..start] : string.Empty;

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
                yield return (pdf.AsSpan(dataStart, length).ToArray(), filter);

            position = end + "endstream".Length;
        }
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static string ConvertToText(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        return Encoding.Latin1.GetString(data);
    }

    private static void ParseContent(string content, StringBuilder sb)
    {
        foreach (Match match in ContentPattern().Matches(content))
        {
            if (match.Groups["str"].Success)
            {
                AppendPdfString(match.Groups["str"].Value[1..^1], sb);
            }
            else if (match.Groups["hex"].Success)
            {
                var hex = new string(match.Groups["hex"].Value
                    .Where(Uri.IsHexDigit).ToArray());
                if (hex.Length >= 2)
                {
                    var bytes = new byte[hex.Length / 2];
                    for (var i = 0; i < bytes.Length; i++)
                        bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                    sb.Append(Encoding.Latin1.GetString(bytes));
                }
            }
            else if (match.Groups["op"].Success)
            {
                var op = match.Groups["op"].Value;
                if (op is "Td" or "TD" or "Tm" or "T*" or "'" or "\"")
                {
                    if (sb.Length > 0 && sb[^1] != '\n')
                        sb.Append('\n');
                }
            }
        }
    }

    private static void AppendPdfString(string raw, StringBuilder sb)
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
                            bytes.Add(Convert.ToByte(octal.ToString(), 8));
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

    [GeneratedRegex(@"(?<str>\((?:\\.|[^\\)])*\))|(?<hex><[0-9A-Fa-f\s]+>)|(?<op>Tj|TJ|Td|TD|Tm|T\*|'|"")",
        RegexOptions.Compiled)]
    private static partial Regex ContentPattern();
}
