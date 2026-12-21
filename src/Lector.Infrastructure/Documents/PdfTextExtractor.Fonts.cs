using System.Globalization;
using System.Text;

namespace Lector.Infrastructure.Documents;

internal static partial class PdfTextExtractor
{
    private sealed class FontMaps
    {
        public Dictionary<string, PdfCMap?> ByResource { get; } = new(StringComparer.Ordinal);
        // Recursos de fuente por objeto de contenido: el nombre /F1 es local a
        // cada /Resources y dos páginas pueden usarlo para fuentes distintas.
        // Un valor null significa «fuente conocida sin CMap»: esa página no
        // debe caer al mapa global de otra.
        public Dictionary<int, Dictionary<string, PdfCMap?>> ByContentObject { get; } = new();
        public HashSet<int> CMapObjects { get; } = new();
    }

    // Un PDF legítimo de 50 MB no necesita más objetos; el límite evita que un
    // archivo malformado con millones de objetos agote la memoria.
    private const int MaxObjects = 100_000;

    private sealed class PdfObject
    {
        public int Number { get; init; }
        public string Dictionary { get; init; } = string.Empty;
        public string? Stream { get; init; }
    }

    /// <summary>
    /// Localiza las fuentes Type0 del documento y construye su mapa /ToUnicode.
    /// También devuelve los números de objeto de los CMaps para no tratarlos como
    /// contenido de página.
    /// </summary>
    private static FontMaps BuildFontMaps(string raw, ImportBudget budget)
    {
        var objects = IndexObjects(raw);
        ExpandObjectStreams(objects, budget);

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
        var reference = FindReference(font.Dictionary, "/ToUnicode");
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
                    Inflate(Encoding.Latin1.GetBytes(cmapObject.Stream), budget));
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

    private static Dictionary<int, PdfObject> IndexObjects(string raw)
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

            if (!IsKeywordAt(raw, objIndex, "obj") ||
                TryReadObjectNumber(raw, objIndex) is not int number)
            {
                position = objIndex + 3;
                continue;
            }

            var bodyStart = objIndex + 3;
            var endObj = FindKeyword(raw, "endobj", bodyStart, raw.Length);
            if (endObj < 0)
                break;

            var valueStart = SkipWhitespace(raw, bodyStart);
            var dictionaryEnd = valueStart;
            string dictionary;
            if (TryReadDictionary(raw, valueStart, out var parsed, out var parsedEnd))
            {
                dictionary = parsed;
                dictionaryEnd = parsedEnd;
            }
            else
            {
                dictionary = raw[bodyStart..endObj];
            }

            var streamIndex = FindKeyword(raw, "stream", dictionaryEnd, endObj);
            if (streamIndex >= 0)
            {
                var dataStart = streamIndex + "stream".Length;
                if (dataStart < raw.Length && raw[dataStart] == '\r') dataStart++;
                if (dataStart < raw.Length && raw[dataStart] == '\n') dataStart++;

                var endStream = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (endStream < 0)
                    break;

                var stream = TrimTrailingEol(raw[dataStart..endStream]);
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
                var nextEnd = FindKeyword(raw, "endobj", after, raw.Length);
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

    /// <summary>Expande los objetos comprimidos dentro de un /ObjStm.</summary>
    private static void ExpandObjectStreams(Dictionary<int, PdfObject> objects, ImportBudget budget)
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
            if (!TryGetInt(objectStream.Dictionary, "/N", out var count) ||
                !TryGetInt(objectStream.Dictionary, "/First", out var first) ||
                count <= 0 || count > 10_000 || first < 0)
                continue;

            string data;
            try
            {
                data = objectStream.Dictionary.Contains("FlateDecode",
                        StringComparison.OrdinalIgnoreCase)
                    ? Encoding.Latin1.GetString(
                        Inflate(Encoding.Latin1.GetBytes(objectStream.Stream!), budget))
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
                if (!TryReadInt(header, ref headerIndex, out var objectNumber) ||
                    !TryReadInt(header, ref headerIndex, out var offset))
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
            if (!IsKeywordAt(dictionary, index, "/Font"))
                continue;

            var valueStart = SkipWhitespace(dictionary, position);
            if (TryReadDictionary(dictionary, valueStart, out var nested, out var end))
            {
                position = end;
                yield return nested;
                continue;
            }

            var referenceIndex = valueStart;
            if (!TryReadReference(dictionary, ref referenceIndex, out var number))
                continue;

            position = referenceIndex;
            if (!objects.TryGetValue(number, out var target))
                continue;

            var targetStart = SkipWhitespace(target.Dictionary, 0);
            if (TryReadDictionary(target.Dictionary, targetStart, out var targetDictionary, out _))
                yield return targetDictionary;
        }
    }

    // Un árbol de páginas real no se anida tanto; el tope corta ciclos /Parent.
    private const int MaxPageTreeDepth = 32;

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
        var index = FindKey(dictionary, "/Type");
        if (index < 0)
            return false;
        var start = SkipWhitespace(dictionary, index + "/Type".Length);
        return IsKeywordAt(dictionary, start, "/Page");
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
            var index = FindKey(current.Dictionary, "/Resources");
            if (index >= 0)
            {
                var start = SkipWhitespace(current.Dictionary, index + "/Resources".Length);
                if (TryReadDictionary(current.Dictionary, start, out var inline, out _))
                    return inline;

                if (TryReadReference(current.Dictionary, ref start, out var reference) &&
                    objects.TryGetValue(reference, out var target))
                {
                    var targetStart = SkipWhitespace(target.Dictionary, 0);
                    if (TryReadDictionary(target.Dictionary, targetStart, out var referenced, out _))
                        return referenced;
                }
                return null;
            }

            if (FindReference(current.Dictionary, "/Parent") is not int parent ||
                !objects.TryGetValue(parent, out var parentObject))
                return null;
            current = parentObject;
        }
        return null;
    }

    /// <summary>Objetos de los flujos de /Contents: una referencia sola o un array.</summary>
    private static IEnumerable<int> EnumerateContentObjects(string pageDictionary)
    {
        var index = FindKey(pageDictionary, "/Contents");
        if (index < 0)
            yield break;

        var position = SkipWhitespace(pageDictionary, index + "/Contents".Length);
        if (TryReadReference(pageDictionary, ref position, out var single))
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
            if (TryReadReference(array, ref position, out var number))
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

            var name = ReadName(dictionary, ref index);
            if (name.Length == 0)
                continue;

            var afterName = index;
            if (!TryReadReference(dictionary, ref index, out var number))
            {
                index = afterName;
                continue;
            }

            yield return (name, number);
        }
    }

    private static int? FindReference(string dictionary, string key)
    {
        var index = FindKey(dictionary, key);
        if (index < 0)
            return null;

        index += key.Length;
        return TryReadReference(dictionary, ref index, out var number) ? number : null;
    }

    private static int FindKey(string text, string key)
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

    private static bool TryGetInt(string dictionary, string key, out int value)
    {
        value = 0;
        var index = FindKey(dictionary, key);
        if (index < 0)
            return false;
        index += key.Length;
        return TryReadInt(dictionary, ref index, out value);
    }

    private static bool TryReadInt(string text, ref int index, out int value)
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

    private static bool TryReadReference(string text, ref int index, out int number)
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

    private static bool TryReadDictionary(string text, int start, out string dictionary,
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

    private static string ReadName(string text, ref int index)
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

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    private static bool IsKeywordAt(string text, int index, string keyword)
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

    private static int FindKeyword(string text, string keyword, int start, int end)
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

    private static string TrimTrailingEol(string value)
    {
        var end = value.Length;
        while (end > 0 && value[end - 1] is '\r' or '\n')
            end--;
        return value[..end];
    }
}
