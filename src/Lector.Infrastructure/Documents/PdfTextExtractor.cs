using System.Text;
using System.Text.RegularExpressions;
using Lector.Core;
using Lector.Infrastructure.Documents.Pdf;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Extractor de texto PDF sin dependencias externas. Cubre flujos de texto con
/// codificación FlateDecode y operadores Tj/TJ/'/": los formatos habituales generados
/// por editores de texto. También interpreta mapas /ToUnicode (bfchar/bfrange) para
/// fuentes Type0 con códigos de uno o dos bytes. No reconoce PDFs escaneados
/// (imágenes) ni cifrados: en ese caso devuelve una cadena vacía y el importador lo
/// indica al usuario.
///
/// Fachada pública de la extracción: orquesta el orden (mapas de fuentes →
/// enumeración de flujos → interpretación de contenido → normalización) y el
/// presupuesto. Cada responsabilidad vive en su colaborador de `Documents/Pdf/`:
/// <see cref="PdfDictionaryReader"/> (sintaxis de objetos), <see cref="PdfObjectReader"/>
/// (índice de objetos), <see cref="PdfInflater"/> (descompresión), <see cref="PdfContentLexer"/>
/// (tokens de contenido), <see cref="PdfContentInterpreter"/> (operadores de texto) y
/// <see cref="PdfFontCatalog"/> (fuentes y páginas).
/// </summary>
internal static partial class PdfTextExtractor
{
    private const int MaxDictionaryWindow = 64 * 1024;

    public static string Extract(byte[] pdf, ImportBudget budget, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var raw = Encoding.Latin1.GetString(pdf);
        var fontMaps = PdfFontCatalog.BuildFontMaps(raw, budget);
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
                // Un flujo dañado se omite; el agotamiento del presupuesto, no.
                try { data = PdfInflater.Inflate(stream, budget); }
                catch (InvalidDataException ex) when (!ImportBudget.IsExceeded(ex)) { continue; }
            }

            var text = ConvertToText(data);
            // Un CMap no es contenido de página; si no se pudo identificar por
            // número de objeto, su texto no debe narrarse.
            if (text.Contains("begincmap", StringComparison.Ordinal) ||
                text.Contains("CIDInit", StringComparison.Ordinal))
                continue;

            // Recursos de la página dueña del flujo si se conocen; si no, el mapa
            // global por nombre (PDF mínimos sin árbol de páginas).
            var contentFonts = objectNumber is int contentObject &&
                               fontMaps.ByContentObject.TryGetValue(contentObject, out var pageFonts)
                ? pageFonts
                : fontMaps.ByResource;
            PdfContentInterpreter.ParseContent(text, sb, contentFonts, ct);
        }
        return Normalize(sb.ToString());
    }

    /// <summary>
    /// Ventana máxima del diccionario que precede a un flujo. Un diccionario PDF
    /// real ocupa unos pocos KB; el tope evita que un archivo lleno de 'stream'
    /// copie el prefijo entero en cada iteración (coste cuadrático de memoria).
    /// </summary>
    private static IEnumerable<(int? ObjectNumber, byte[] Data, string Dict)> EnumerateStreams(
        string latin, byte[] pdf)
    {
        var position = 0;
        // Búsqueda monotónica del último 'obj' anterior a cada 'stream': nunca
        // retrocede, así que el total del documento es lineal. Un LastIndexOf
        // por flujo era cuadrático con muchos 'stream' y ningún 'obj'.
        var objSearch = 0;
        var lastObj = -1;
        while (position < latin.Length)
        {
            var start = latin.IndexOf("stream", position, StringComparison.Ordinal);
            if (start < 0) yield break;

            while (objSearch < latin.Length)
            {
                var candidate = latin.IndexOf("obj", objSearch, StringComparison.Ordinal);
                if (candidate < 0)
                {
                    // No hay más 'obj': sin esto cada 'stream' restante volvía a
                    // recorrer todo el documento buscando en vano.
                    objSearch = latin.Length;
                    break;
                }
                if (candidate >= start) break;
                lastObj = candidate;
                objSearch = candidate + "obj".Length;
            }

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
            {
                // El diccionario (hasta 64 K) solo se materializa cuando hay datos.
                var dictStart = lastObj >= 0 ? lastObj + "obj".Length : 0;
                if (start - dictStart > MaxDictionaryWindow)
                    dictStart = start - MaxDictionaryWindow;
                yield return (PdfObjectReader.TryReadObjectNumber(latin, lastObj),
                    pdf.AsSpan(dataStart, length).ToArray(), latin[dictStart..start]);
            }

            position = end + "endstream".Length;
        }
    }

    private static string ConvertToText(byte[] data)
    {
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        return Encoding.Latin1.GetString(data);
    }

    /// <summary>
    /// Una sola pasada: recorta cada línea y descarta las vacías sin crear un
    /// string por línea (millones de líneas agotaban la memoria antes).
    /// </summary>
    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lineStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\r' or '\n'))
                continue;

            AppendTrimmedLine(sb, text, lineStart, i);
            if (i < text.Length && text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
            lineStart = i + 1;
        }
        return sb.ToString();
    }

    private static void AppendTrimmedLine(StringBuilder sb, string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (start >= end) return;
        if (sb.Length > 0) sb.Append('\n');
        sb.Append(text, start, end - start);
    }

    [GeneratedRegex(@"/Subtype\s*/Image|/Length1\b|/Type\s*/XRef|/Type\s*/ObjStm",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex NonContentStreamPattern();
}
