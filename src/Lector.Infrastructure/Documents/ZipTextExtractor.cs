using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lector.Infrastructure.Documents;

/// <summary>Extrae texto de contenedores ZIP: DOCX (WordprocessingML) y EPUB (XHTML).</summary>
internal static class ZipTextExtractor
{
    // Un EPUB/DOCX malicioso puede declarar entradas diminutas que se expanden a GB.
    private const long MaxEntryBytes = 50 * 1024 * 1024;

    public static string ExtractDocx(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var sb = new StringBuilder();

        foreach (var name in new[] { "word/document.xml", "word/footnotes.xml", "word/endnotes.xml" })
        {
            var entry = archive.GetEntry(name);
            if (entry is null) continue;

            var document = LoadSafe(entry);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            foreach (var paragraph in document.Descendants(w + "p"))
            {
                var line = string.Concat(paragraph.Descendants(w + "t").Select(t => t.Value));
                if (line.Length > 0)
                    sb.AppendLine(line);
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string ExtractEpub(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var sb = new StringBuilder();

        // Los documentos XHTML del EPUB se leen en orden de spine cuando es posible;
        // si no, por nombre de archivo (convención habitual OEBPS/*.xhtml).
        var ordered = new List<ZipArchiveEntry>();
        var container = archive.GetEntry("META-INF/container.xml");
        if (container is not null)
        {
            var xml = LoadSafe(container);
            var rootFile = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
            if (!string.IsNullOrWhiteSpace(rootFile))
            {
                var opf = archive.GetEntry(rootFile);
                if (opf is not null)
                {
                    var opfXml = LoadSafe(opf);
                    var ids = opfXml.Descendants()
                        .Where(e => e.Name.LocalName == "itemref")
                        .Select(e => e.Attribute("idref")?.Value)
                        .Where(v => v is not null)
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

                    var baseDir = Path.GetDirectoryName(rootFile.Replace('\\', '/')) ?? string.Empty;
                    foreach (var id in ids)
                    {
                        if (id is null || !items.TryGetValue(id, out var rawHref)) continue;
                        var decodedHref = Uri.UnescapeDataString(rawHref.Replace('\\', '/'));
                        var combined = string.IsNullOrEmpty(baseDir) ? decodedHref : $"{baseDir}/{decodedHref}";
                        var full = NormalizePath(combined);
                        var entry = archive.GetEntry(full) ?? archive.Entries.FirstOrDefault(e =>
                            e.FullName.EndsWith(NormalizePath(decodedHref), StringComparison.OrdinalIgnoreCase));
                        if (entry is not null)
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
                e.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)));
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
            var xml = LoadSafe(entry);
            foreach (var el in xml.Descendants().Where(e => blocks.Contains(e.Name.LocalName)))
            {
                // Solo se empieza por bloques exteriores; AppendBlock recorre los
                // hijos en orden y publica cada bloque hoja una sola vez.
                if (el.Ancestors().Any(a => blocks.Contains(a.Name.LocalName)))
                    continue;
                AppendBlock(el, blocks, sb);
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendBlock(XElement element, HashSet<string> blocks, StringBuilder sb)
    {
        // Sin bloques hijos, Value conserva unido el texto inline (em, a, span…).
        if (!element.Elements().Any(e => blocks.Contains(e.Name.LocalName)))
        {
            var value = element.Value.Trim();
            if (value.Length > 0)
                sb.AppendLine(value);
            return;
        }

        // Con bloques hijos se recorren los nodos en orden: el texto directo y los
        // hijos inline se publican como líneas, y los bloques se procesan aparte.
        foreach (var node in element.Nodes())
        {
            if (node is XText text)
            {
                var value = text.Value.Trim();
                if (value.Length > 0)
                    sb.AppendLine(value);
            }
            else if (node is XElement child)
            {
                if (blocks.Contains(child.Name.LocalName))
                {
                    AppendBlock(child, blocks, sb);
                }
                else
                {
                    var value = child.Value.Trim();
                    if (value.Length > 0)
                        sb.AppendLine(value);
                }
            }
        }
    }

    /// <summary>Carga un XML de la entrada con límite de tamaño y sin resolución externa.</summary>
    private static XDocument LoadSafe(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxEntryBytes)
            throw new InvalidDataException("Entrada demasiado grande.");

        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, CreateSettings());
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            // Los EPUB 2 incluyen un DOCTYPE XHTML y a veces entidades como &nbsp;.
            // Se reintenta con el marcado saneado: sin DOCTYPE, sin declaración XML
            // (ya está decodificado) y con las entidades HTML convertidas a texto.
            using var stream = entry.Open();
            using var text = new StreamReader(stream, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            var markup = ReadLimited(text);
            using var sanitized = new StringReader(SanitizeMarkup(markup));
            using var reader = XmlReader.Create(sanitized, CreateSettings());
            return XDocument.Load(reader);
        }
    }

    private static XmlReaderSettings CreateSettings() => new()
    {
        // Ignore descarta el DOCTYPE sin resolver recursos externos. Si aparecen
        // entidades no declaradas, LoadSafe reintenta con SanitizeMarkup.
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = MaxEntryBytes
    };

    private static string ReadLimited(TextReader reader)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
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
        var index = text.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var i = index + "<!DOCTYPE".Length;
            var quote = '\0';
            var brackets = 0;
            for (; i < text.Length; i++)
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
                else if (c == '>' && brackets == 0) { i++; break; }
            }
            text = text.Remove(index, i - index);
            index = text.IndexOf("<!DOCTYPE", index, StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    private static string RemoveXmlDeclaration(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            return text;
        var end = trimmed.IndexOf("?>", StringComparison.Ordinal);
        return end >= 0 ? trimmed[(end + 2)..] : text;
    }

    /// <summary>Convierte entidades HTML no predefinidas (&amp;nbsp;, &amp;mdash;…) a caracteres.</summary>
    private static string ExpandNamedEntities(string text) =>
        Regex.Replace(text, @"&([A-Za-z][A-Za-z0-9]+);", match =>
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
