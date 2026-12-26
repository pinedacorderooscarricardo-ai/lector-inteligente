using System.Text;
using System.Text.RegularExpressions;
using Lector.Core;
using Lector.Infrastructure.Documents;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>
/// Mapas de fuentes Type0 del documento: localiza las fuentes, construye su mapa
/// /ToUnicode (<see cref="PdfCMap"/>) y asocia los recursos de fuente de cada
/// página a sus flujos de contenido. También devuelve los números de objeto de
/// los CMaps para que la fachada no los trate como contenido de página.
/// </summary>
internal static partial class PdfFontCatalog
{
    private const string UnsupportedCmap =
        "El PDF usa fuentes Type0/CMap sin un mapa Unicode (/ToUnicode) utilizable";

    // Un árbol de páginas real no se anida tanto; el tope corta ciclos /Parent.
    private const int MaxPageTreeDepth = 32;

    internal sealed class FontMaps
    {
        public Dictionary<string, PdfCMap?> ByResource { get; } = new(StringComparer.Ordinal);
        // Recursos de fuente por objeto de contenido: el nombre /F1 es local a
        // cada /Resources y dos páginas pueden usarlo para fuentes distintas.
        // Un valor null significa «fuente conocida sin CMap»: esa página no
        // debe caer al mapa global de otra.
        public Dictionary<int, Dictionary<string, PdfCMap?>> ByContentObject { get; } = new();
        public HashSet<int> CMapObjects { get; } = new();
    }

    [GeneratedRegex(@"/Subtype\s*/Type0\b", RegexOptions.Compiled | RegexOptions.IgnoreCase,
        RegexSafety.TimeoutMilliseconds)]
    private static partial Regex Type0Pattern();

    internal static FontMaps BuildFontMaps(string raw, ImportBudget budget)
    {
        var objects = PdfObjectReader.IndexObjects(raw);
        PdfObjectReader.ExpandObjectStreams(objects, budget);

        var result = new FontMaps();
        var hasType0 = false;
        foreach (var obj in objects.Values)
        {
            if (Type0Pattern().IsMatch(obj.Dictionary))
            {
                hasType0 = true;
                break;
            }
        }

        // Cada objeto de fuente se interpreta (e infla) una sola vez aunque
        // muchas páginas lo referencien con el mismo o distinto nombre.
        var cmapByFontObject = new Dictionary<int, PdfCMap?>();
        foreach (var obj in objects.Values)
        {
            foreach (var resources in FindFontDictionaries(obj.Dictionary, objects))
            {
                foreach (var (name, fontNumber) in ParseFontEntries(resources))
                {
                    if (!objects.TryGetValue(fontNumber, out var font) ||
                        !Type0Pattern().IsMatch(font.Dictionary))
                        continue;

                    if (!cmapByFontObject.TryGetValue(fontNumber, out var cmap))
                    {
                        cmap = BuildCMap(font, objects, result.CMapObjects, budget);
                        cmapByFontObject[fontNumber] = cmap;
                    }
                    if (cmap is null)
                        throw new InvalidDataException(UnsupportedCmap);

                    result.ByResource[name] = cmap;
                }
            }
        }

        // Hay fuentes Type0 pero ninguna se pudo asociar a un recurso /Font: el
        // documento no se puede interpretar con garantías.
        if (hasType0 && result.ByResource.Count == 0)
            throw new InvalidDataException(UnsupportedCmap);

        AssociatePageFonts(objects, cmapByFontObject, result);

        return result;
    }

    private static PdfCMap? BuildCMap(PdfObject font,
        IReadOnlyDictionary<int, PdfObject> objects, HashSet<int> cmapObjects, ImportBudget budget)
    {
        var reference = PdfDictionaryReader.FindReference(font.Dictionary, "/ToUnicode");
        if (reference is null ||
            !objects.TryGetValue(reference.Value, out var cmapObject) ||
            cmapObject.Stream is null)
            return null;

        string content = cmapObject.Stream;
        if (cmapObject.Dictionary.Contains("FlateDecode", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                content = Encoding.Latin1.GetString(
                    PdfInflater.Inflate(Encoding.Latin1.GetBytes(cmapObject.Stream), budget));
            }
            catch (InvalidDataException ex) when (!ImportBudget.IsExceeded(ex))
            {
                return null;
            }
        }
        else
        {
            // Un CMap sin comprimir también ocupa memoria: se cobra al presupuesto
            // global igual que la salida de Inflate.
            budget.Charge(content.Length);
        }

        var cmap = PdfCMap.Parse(content);
        if (cmap is null)
            return null;

        cmapObjects.Add(cmapObject.Number);
        return cmap;
    }

    private static IEnumerable<string> FindFontDictionaries(string dictionary,
        IReadOnlyDictionary<int, PdfObject> objects)
    {
        var position = 0;
        while (position < dictionary.Length)
        {
            var index = dictionary.IndexOf("/Font", position, StringComparison.Ordinal);
            if (index < 0)
                yield break;

            position = index + "/Font".Length;
            if (!PdfDictionaryReader.IsKeywordAt(dictionary, index, "/Font"))
                continue;

            var valueStart = PdfDictionaryReader.SkipWhitespace(dictionary, position);
            if (PdfDictionaryReader.TryReadDictionary(dictionary, valueStart, out var nested, out var end))
            {
                position = end;
                yield return nested;
                continue;
            }

            var referenceIndex = valueStart;
            if (!PdfDictionaryReader.TryReadReference(dictionary, ref referenceIndex, out var number))
                continue;

            position = referenceIndex;
            if (!objects.TryGetValue(number, out var target))
                continue;

            var targetStart = PdfDictionaryReader.SkipWhitespace(target.Dictionary, 0);
            if (PdfDictionaryReader.TryReadDictionary(target.Dictionary, targetStart, out var targetDictionary, out _))
                yield return targetDictionary;
        }
    }

    /// <summary>
    /// Asocia a cada flujo de contenido los recursos de fuente de su página: dos
    /// páginas pueden reutilizar /F1 para fuentes distintas y un mapa global por
    /// nombre decodificaría el texto de una con el CMap de la otra. Sin árbol de
    /// páginas (PDF mínimos) no hay asociación y se conserva el mapa global.
    /// </summary>
    private static void AssociatePageFonts(Dictionary<int, PdfObject> objects,
        Dictionary<int, PdfCMap?> cmapByFontObject, FontMaps result)
    {
        foreach (var page in objects.Values)
        {
            if (!IsPageObject(page.Dictionary))
                continue;

            var resources = FindInheritedResources(page, objects);
            if (resources is null)
                continue;

            Dictionary<string, PdfCMap?>? pageMap = null;
            foreach (var fontDictionary in FindFontDictionaries(resources, objects))
            {
                foreach (var (name, fontNumber) in ParseFontEntries(fontDictionary))
                {
                    if (!objects.TryGetValue(fontNumber, out var font))
                        continue;

                    PdfCMap? cmap = null;
                    if (Type0Pattern().IsMatch(font.Dictionary))
                        cmap = cmapByFontObject.TryGetValue(fontNumber, out var built) ? built : null;

                    (pageMap ??= new Dictionary<string, PdfCMap?>(StringComparer.Ordinal))[name] = cmap;
                }
            }

            if (pageMap is null)
                continue;

            foreach (var contentObject in EnumerateContentObjects(page.Dictionary))
                result.ByContentObject.TryAdd(contentObject, pageMap);
        }
    }

    /// <summary>/Type /Page exacto: /Pages es el nodo del árbol, no una página.</summary>
    private static bool IsPageObject(string dictionary)
    {
        var index = PdfDictionaryReader.FindKey(dictionary, "/Type");
        if (index < 0)
            return false;
        var start = PdfDictionaryReader.SkipWhitespace(dictionary, index + "/Type".Length);
        return PdfDictionaryReader.IsKeywordAt(dictionary, start, "/Page");
    }

    /// <summary>
    /// Diccionario /Resources de una página: el propio o el heredado de sus
    /// ancestros /Parent, como define el formato.
    /// </summary>
    private static string? FindInheritedResources(PdfObject page,
        Dictionary<int, PdfObject> objects)
    {
        var current = page;
        for (var depth = 0; depth < MaxPageTreeDepth; depth++)
        {
            var index = PdfDictionaryReader.FindKey(current.Dictionary, "/Resources");
            if (index >= 0)
            {
                var start = PdfDictionaryReader.SkipWhitespace(current.Dictionary, index + "/Resources".Length);
                if (PdfDictionaryReader.TryReadDictionary(current.Dictionary, start, out var inline, out _))
                    return inline;

                if (PdfDictionaryReader.TryReadReference(current.Dictionary, ref start, out var reference) &&
                    objects.TryGetValue(reference, out var target))
                {
                    var targetStart = PdfDictionaryReader.SkipWhitespace(target.Dictionary, 0);
                    if (PdfDictionaryReader.TryReadDictionary(target.Dictionary, targetStart, out var referenced, out _))
                        return referenced;
                }
                return null;
            }

            if (PdfDictionaryReader.FindReference(current.Dictionary, "/Parent") is not int parent ||
                !objects.TryGetValue(parent, out var parentObject))
                return null;
            current = parentObject;
        }
        return null;
    }

    /// <summary>Objetos de los flujos de /Contents: una referencia sola o un array.</summary>
    private static IEnumerable<int> EnumerateContentObjects(string pageDictionary)
    {
        var index = PdfDictionaryReader.FindKey(pageDictionary, "/Contents");
        if (index < 0)
            yield break;

        var position = PdfDictionaryReader.SkipWhitespace(pageDictionary, index + "/Contents".Length);
        if (PdfDictionaryReader.TryReadReference(pageDictionary, ref position, out var single))
        {
            yield return single;
            yield break;
        }

        if (position >= pageDictionary.Length || pageDictionary[position] != '[')
            yield break;

        var end = pageDictionary.IndexOf(']', position);
        if (end < 0)
            end = pageDictionary.Length;
        var array = pageDictionary[..end];
        while (position < array.Length)
        {
            if (PdfDictionaryReader.TryReadReference(array, ref position, out var number))
                yield return number;
            else
                position++;
        }
    }

    private static IEnumerable<(string Name, int ObjectNumber)> ParseFontEntries(
        string dictionary)
    {
        var index = 0;
        while (index < dictionary.Length)
        {
            if (dictionary[index] != '/')
            {
                index++;
                continue;
            }

            var name = PdfDictionaryReader.ReadName(dictionary, ref index);
            if (name.Length == 0)
                continue;

            var afterName = index;
            if (!PdfDictionaryReader.TryReadReference(dictionary, ref index, out var number))
            {
                index = afterName;
                continue;
            }

            yield return (name, number);
        }
    }
}
