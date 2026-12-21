using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Lector.Core;

namespace Lector.Infrastructure.Documents;

/// <summary>Extrae texto de contenedores ZIP: DOCX (WordprocessingML) y EPUB (XHTML).</summary>
internal static class ZipTextExtractor
{
    // Un EPUB/DOCX malicioso puede declarar entradas diminutas que se expanden a GB.
    private const long MaxEntryBytes = 50 * 1024 * 1024;

    // Tope de anidación: el recorrido es iterativo, pero la profundidad la fija
    // el documento y un valor arbitrario agota la pila o el presupuesto de CPU.
    private const int MaxNestingDepth = 128;

    // Tope de capítulos del spine: un OPF manipulado no debe multiplicar las
    // lecturas del ZIP ni el trabajo de análisis.
    private const int MaxSpineItems = 10_000;

    public static string ExtractDocx(string path, ImportBudget budget, CancellationToken ct = default)
    {
        using var archive = ZipFile.OpenRead(path);
        var sb = new BudgetStringBuilder(budget);

        foreach (var name in new[] { "word/document.xml", "word/footnotes.xml", "word/endnotes.xml" })
        {
            ct.ThrowIfCancellationRequested();
            var entry = archive.GetEntry(name);
            if (entry is null) continue;

            var document = LoadSafe(entry, ct);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            foreach (var paragraph in document.Descendants(w + "p"))
            {
                ct.ThrowIfCancellationRequested();
                var line = string.Concat(paragraph.Descendants(w + "t").Select(t => t.Value));
                if (line.Length > 0)
                    sb.AppendLine(line);
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string ExtractEpub(string path, ImportBudget budget, CancellationToken ct = default)
    {
        using var archive = ZipFile.OpenRead(path);
        var sb = new BudgetStringBuilder(budget);

        // Los documentos XHTML del EPUB se leen en orden de spine cuando es posible;
        // si no, por nombre de archivo (convención habitual OEBPS/*.xhtml).
        var ordered = new List<ZipArchiveEntry>();
        var container = archive.GetEntry("META-INF/container.xml");
        if (container is not null)
        {
            var xml = LoadSafe(container, ct);
            var rootFile = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
            if (!string.IsNullOrWhiteSpace(rootFile))
            {
                var opf = archive.GetEntry(rootFile);
                if (opf is not null)
                {
                    var opfXml = LoadSafe(opf, ct);
                    // Un spine puede repetir el mismo itemref: se conserva el
                    // orden de la primera aparición y se acota el total.
                    var ids = opfXml.Descendants()
                        .Where(e => e.Name.LocalName == "itemref")
                        .Select(e => e.Attribute("idref")?.Value)
                        .Where(v => v is not null)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(MaxSpineItems)
                        .ToArray();

                    var items = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in opfXml.Descendants().Where(e => e.Name.LocalName == "item"))
                    {
                        var id = item.Attribute("id")?.Value ?? string.Empty;
                        var href = item.Attribute("href")?.Value ?? string.Empty;
                        // Un manifiesto con ids repetidos es inválido, pero no debe
                        // hacer fallar toda la importación: se conserva el primero.
                        items.TryAdd(id, href);
                    }

                    // Índice de entradas por ruta normalizada y por cada sufijo de
                    // segmento: resuelve el spine y el respaldo del href sin
                    // recorrer el ZIP entero por cada referencia.
                    var entriesBySuffix = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var archiveEntry in archive.Entries)
                    {
                        var normalized = NormalizePath(archiveEntry.FullName);
                        if (normalized.Length == 0) continue;
                        entriesBySuffix.TryAdd(normalized, archiveEntry);
                        for (var slash = normalized.IndexOf('/'); slash >= 0;
                             slash = normalized.IndexOf('/', slash + 1))
                            entriesBySuffix.TryAdd(normalized[(slash + 1)..], archiveEntry);
                    }

                    var baseDir = Path.GetDirectoryName(rootFile.Replace('\\', '/')) ?? string.Empty;
                    var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var id in ids)
                    {
                        if (id is null || !items.TryGetValue(id, out var rawHref)) continue;
                        var decodedHref = Uri.UnescapeDataString(rawHref.Replace('\\', '/'));
                        var combined = string.IsNullOrEmpty(baseDir) ? decodedHref : $"{baseDir}/{decodedHref}";
                        if (!entriesBySuffix.TryGetValue(NormalizePath(combined), out var entry) &&
                            !entriesBySuffix.TryGetValue(NormalizePath(decodedHref), out entry))
                            continue;
                        if (seenEntries.Add(entry.FullName))
                            ordered.Add(entry);
                    }
                }
            }
        }

        if (ordered.Count == 0)
        {
            ordered.AddRange(archive.Entries.Where(e =>
                e.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)).Take(MaxSpineItems));
        }

        var blocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "p", "h1", "h2", "h3", "h4", "h5", "h6", "li",
            "blockquote", "td", "th", "dt", "dd",
            // Contenedores: permiten recorrer listas y tablas sin concatenar
            // el texto de sus bloques hijos (por ejemplo <li><p>…</p></li>).
            "ul", "ol", "dl", "table", "thead", "tbody", "tfoot", "tr"
        };

        foreach (var entry in ordered)
        {
            ct.ThrowIfCancellationRequested();
            var xml = LoadSafe(entry, ct);
            foreach (var el in xml.Descendants().Where(e => blocks.Contains(e.Name.LocalName)))
            {
                ct.ThrowIfCancellationRequested();
                // Solo se empieza por bloques exteriores; AppendBlock recorre los
                // hijos en orden y publica cada bloque hoja una sola vez.
                if (el.Ancestors().Any(a => blocks.Contains(a.Name.LocalName)))
                    continue;
                AppendBlock(el, blocks, sb);
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Recorrido iterativo en orden de documento. La recursión original permitía
    /// que una anidación controlada por el archivo agotara la pila; aquí cada
    /// nivel se controla y se rechaza explícitamente al superar el tope.
    /// </summary>
    private static void AppendBlock(XElement element, HashSet<string> blocks, BudgetStringBuilder sb)
    {
        var pending = new Stack<(XNode Node, int Depth, bool EmitOnly)>();
        pending.Push((element, 0, false));

        while (pending.Count > 0)
        {
            var (node, depth, emitOnly) = pending.Pop();
            if (!emitOnly && depth > MaxNestingDepth)
                throw new InvalidDataException("El documento tiene una anidación excesiva.");

            if (emitOnly || node is XText)
            {
                var value = (node as XText)?.Value ?? (node as XElement)?.Value ?? string.Empty;
                value = value.Trim();
                if (value.Length > 0)
                    sb.AppendLine(value);
                continue;
            }
            if (node is not XElement current)
                continue;

            // Sin bloques hijos, Value conserva unido el texto inline (em, a, span…).
            if (!current.Elements().Any(e => blocks.Contains(e.Name.LocalName)))
            {
                var value = current.Value.Trim();
                if (value.Length > 0)
                    sb.AppendLine(value);
                continue;
            }

            // Se apila en orden inverso para pop en orden de documento. Los hijos
            // que no son bloques se emiten como texto, igual que en la versión
            // recursiva: no se abre un nuevo nivel de anidación para ellos.
            var children = current.Nodes().ToArray();
            for (var i = children.Length - 1; i >= 0; i--)
            {
                var child = children[i];
                var isBlock = child is XElement childElement && blocks.Contains(childElement.Name.LocalName);
                pending.Push((child, depth + 1, !isBlock));
            }
        }
    }

    /// <summary>Carga un XML de la entrada con límite de tamaño y sin resolución externa.</summary>
    private static XDocument LoadSafe(ZipArchiveEntry entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entry.Length > MaxEntryBytes)
            throw new InvalidDataException("Entrada demasiado grande.");

        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, CreateSettings());
            return LoadSafeCore(reader);
        }
        catch (XmlException)
        {
            // Los EPUB 2 incluyen un DOCTYPE XHTML y a veces entidades como &nbsp;.
            // Se reintenta con el marcado saneado: sin DOCTYPE, sin declaración XML
            // (ya está decodificado) y con las entidades HTML convertidas a texto.
            using var stream = entry.Open();
            using var text = new StreamReader(stream, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            var markup = ReadLimited(text, ct);
            using var sanitized = new StringReader(SanitizeMarkup(markup));
            using var reader = XmlReader.Create(sanitized, CreateSettings());
            try
            {
                return LoadSafeCore(reader);
            }
            catch (XmlException ex)
            {
                // El saneado no bastó: el documento está dañado, no es un fallo
                // interno. Se normaliza a InvalidDataException, que el usuario ve
                // como «formato no válido» en lugar de «error inesperado».
                throw new InvalidDataException("El XML del documento no es válido.", ex);
            }
        }
    }

    private static XDocument LoadSafeCore(XmlReader reader)
    {
        var document = XDocument.Load(reader);
        if (document.Root is not null)
        {
            var pending = new Stack<(XElement Element, int Depth)>();
            pending.Push((document.Root, 1));
            while (pending.Count > 0)
            {
                var (element, depth) = pending.Pop();
                if (depth > MaxNestingDepth)
                    throw new InvalidDataException("El documento tiene una anidación excesiva.");
                foreach (var child in element.Elements())
                    pending.Push((child, depth + 1));
            }
        }
        return document;
    }

    private static XmlReaderSettings CreateSettings() => new()
    {
        // Ignore descarta el DOCTYPE sin resolver recursos externos. Si aparecen
        // entidades no declaradas, LoadSafe reintenta con SanitizeMarkup.
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = MaxEntryBytes
    };

    private static string ReadLimited(TextReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length + read > MaxEntryBytes)
                throw new InvalidDataException("Entrada demasiado grande.");
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    private static string SanitizeMarkup(string markup)
    {
        markup = RemoveDoctype(markup);
        markup = RemoveXmlDeclaration(markup);
        return ExpandNamedEntities(markup);
    }

    /// <summary>Elimina <c>&lt;!DOCTYPE ...&gt;</c> respetando comillas y subconjuntos internos.</summary>
    private static string RemoveDoctype(string text)
    {
        // Una sola pasada: Repeated string.Remove desplazaba el resto del texto
        // y tenía coste O(n·k) con Many DOCTYPE (DoS al saneado de EPUB).
        const string marker = "<!DOCTYPE";
        var sb = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            if (text.AsSpan(index).StartsWith(marker, StringComparison.OrdinalIgnoreCase))
            {
                index = FindDoctypeEnd(text, index + marker.Length);
                continue;
            }
            sb.Append(text[index++]);
        }
        return sb.ToString();
    }

    private static int FindDoctypeEnd(string text, int start)
    {
        var quote = '\0';
        var brackets = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c == '[') brackets++;
            else if (c == ']' && brackets > 0) brackets--;
            else if (c == '>' && brackets == 0) return i + 1;
        }
        return text.Length;
    }

    private static string RemoveXmlDeclaration(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            return text;
        var end = trimmed.IndexOf("?>", StringComparison.Ordinal);
        return end >= 0 ? trimmed[(end + 2)..] : text;
    }

    /// <summary>
    /// Entidades HTML con nombre del marcado XHTML. El patrón es lineal, pero
    /// lleva el límite de tiempo del proyecto por defensa en profundidad: el
    /// texto proviene de un documento no confiable.
    /// </summary>
    private static readonly Regex NamedEntityPattern =
        new(@"&([A-Za-z][A-Za-z0-9]+);", RegexOptions.None, RegexSafety.Timeout);

    /// <summary>Convierte entidades HTML no predefinidas (&amp;nbsp;, &amp;mdash;…) a caracteres.</summary>
    private static string ExpandNamedEntities(string text) =>
        NamedEntityPattern.Replace(text, match =>
        {
            var name = match.Groups[1].Value;
            // Las cinco entidades XML predefinidas deben seguir siendo referencias.
            if (name is "amp" or "lt" or "gt" or "quot" or "apos")
                return match.Value;
            var decoded = WebUtility.HtmlDecode(match.Value);
            return string.Equals(decoded, match.Value, StringComparison.Ordinal)
                ? match.Value
                : decoded;
        });

    /// <summary>Resuelve '.' y '..' y unifica separadores sin salir de la raíz del ZIP.</summary>
    private static string NormalizePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || part == ".")
                continue;
            if (part == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }
}
