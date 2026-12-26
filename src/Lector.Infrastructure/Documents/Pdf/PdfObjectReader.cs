using System.Globalization;
using System.Text;
using Lector.Infrastructure.Documents;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>Objeto PDF indirecto: su diccionario y, si lo tiene, su flujo.</summary>
internal sealed class PdfObject
{
    public int Number { get; init; }
    public string Dictionary { get; init; } = string.Empty;
    public string? Stream { get; init; }
}

/// <summary>
/// Índice de objetos del documento: localiza "N G obj … endobj" con su flujo y
/// expande los objetos comprimidos dentro de un /ObjStm. Es la pieza que alimenta
/// al catálogo de fuentes y a la enumeración de flujos de contenido.
/// </summary>
internal static class PdfObjectReader
{
    // Un PDF legítimo de 50 MB no necesita más objetos; el límite evita que un
    // archivo malformado con millones de objetos agote la memoria.
    private const int MaxObjects = 100_000;

    internal static Dictionary<int, PdfObject> IndexObjects(string raw)
    {
        var objects = new Dictionary<int, PdfObject>();
        var position = 0;
        while (position < raw.Length)
        {
            if (objects.Count >= MaxObjects)
                break;

            var objIndex = raw.IndexOf("obj", position, StringComparison.Ordinal);
            if (objIndex < 0)
                break;

            if (!PdfDictionaryReader.IsKeywordAt(raw, objIndex, "obj") ||
                TryReadObjectNumber(raw, objIndex) is not int number)
            {
                position = objIndex + 3;
                continue;
            }

            var bodyStart = objIndex + 3;
            var endObj = PdfDictionaryReader.FindKeyword(raw, "endobj", bodyStart, raw.Length);
            if (endObj < 0)
                break;

            var valueStart = PdfDictionaryReader.SkipWhitespace(raw, bodyStart);
            var dictionaryEnd = valueStart;
            string dictionary;
            if (PdfDictionaryReader.TryReadDictionary(raw, valueStart, out var parsed, out var parsedEnd))
            {
                dictionary = parsed;
                dictionaryEnd = parsedEnd;
            }
            else
            {
                dictionary = raw[bodyStart..endObj];
            }

            var streamIndex = PdfDictionaryReader.FindKeyword(raw, "stream", dictionaryEnd, endObj);
            if (streamIndex >= 0)
            {
                var dataStart = streamIndex + "stream".Length;
                if (dataStart < raw.Length && raw[dataStart] == '\r') dataStart++;
                if (dataStart < raw.Length && raw[dataStart] == '\n') dataStart++;

                var endStream = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (endStream < 0)
                    break;

                var stream = PdfDictionaryReader.TrimTrailingEol(raw[dataStart..endStream]);
                if (!objects.ContainsKey(number))
                {
                    objects[number] = new PdfObject
                    {
                        Number = number,
                        Dictionary = dictionary,
                        Stream = stream
                    };
                }

                var after = endStream + "endstream".Length;
                var nextEnd = PdfDictionaryReader.FindKeyword(raw, "endobj", after, raw.Length);
                position = nextEnd >= 0 ? nextEnd + "endobj".Length : after;
            }
            else
            {
                if (!objects.ContainsKey(number))
                {
                    objects[number] = new PdfObject
                    {
                        Number = number,
                        Dictionary = dictionary,
                        Stream = null
                    };
                }
                position = endObj + "endobj".Length;
            }
        }

        return objects;
    }

    /// <summary>Lee el número de objeto que precede a la palabra "obj".</summary>
    internal static int? TryReadObjectNumber(string latin, int objIndex)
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

    /// <summary>Expande los objetos comprimidos dentro de un /ObjStm.</summary>
    internal static void ExpandObjectStreams(Dictionary<int, PdfObject> objects, ImportBudget budget)
    {
        var objectStreams = objects.Values
            .Where(o => o.Stream is not null &&
                        o.Dictionary.Contains("/ObjStm", StringComparison.Ordinal))
            .ToArray();

        foreach (var objectStream in objectStreams)
        {
            // La expansión también cuenta para el límite global: un archivo con
            // muchos /ObjStm no debe poder inflar el índice indefinidamente.
            if (objects.Count >= MaxObjects)
                break;
            if (!PdfDictionaryReader.TryGetInt(objectStream.Dictionary, "/N", out var count) ||
                !PdfDictionaryReader.TryGetInt(objectStream.Dictionary, "/First", out var first) ||
                count <= 0 || count > 10_000 || first < 0)
                continue;

            string data;
            try
            {
                data = objectStream.Dictionary.Contains("FlateDecode",
                        StringComparison.OrdinalIgnoreCase)
                    ? Encoding.Latin1.GetString(
                        PdfInflater.Inflate(Encoding.Latin1.GetBytes(objectStream.Stream!), budget))
                    : objectStream.Stream!;
            }
            catch (InvalidDataException ex) when (!ImportBudget.IsExceeded(ex))
            {
                continue;
            }

            if (first > data.Length)
                continue;

            var header = data[..first];
            var pairs = new List<(int Number, int Offset)>();
            var headerIndex = 0;
            for (var n = 0; n < count; n++)
            {
                if (!PdfDictionaryReader.TryReadInt(header, ref headerIndex, out var objectNumber) ||
                    !PdfDictionaryReader.TryReadInt(header, ref headerIndex, out var offset))
                    break;
                pairs.Add((objectNumber, offset));
            }

            for (var p = 0; p < pairs.Count; p++)
            {
                if (objects.Count >= MaxObjects)
                    break;
                var start = first + pairs[p].Offset;
                var end = p + 1 < pairs.Count
                    ? first + pairs[p + 1].Offset
                    : data.Length;
                if (start < first || start >= data.Length ||
                    end > data.Length || end < start)
                    continue;
                if (objects.ContainsKey(pairs[p].Number))
                    continue;

                objects[pairs[p].Number] = new PdfObject
                {
                    Number = pairs[p].Number,
                    Dictionary = data[start..end],
                    Stream = null
                };
            }
        }
    }
}
