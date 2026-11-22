using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Lector.Infrastructure.Documents;

/// <summary>Extrae texto de contenedores ZIP: DOCX (WordprocessingML) y EPUB (XHTML).</summary>
internal static class ZipTextExtractor
{
    public static string ExtractDocx(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var sb = new StringBuilder();

        foreach (var name in new[] { "word/document.xml", "word/footnotes.xml", "word/endnotes.xml" })
        {
            var entry = archive.GetEntry(name);
            if (entry is null) continue;

            using var stream = entry.Open();
            var document = XDocument.Load(stream);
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
            using var stream = container.Open();
            var xml = XDocument.Load(stream);
            var rootFile = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
            if (!string.IsNullOrWhiteSpace(rootFile))
            {
                var opf = archive.GetEntry(rootFile);
                if (opf is not null)
                {
                    using var opfStream = opf.Open();
                    var opfXml = XDocument.Load(opfStream);
                    var ids = opfXml.Descendants()
                        .Where(e => e.Name.LocalName == "itemref")
                        .Select(e => e.Attribute("idref")?.Value)
                        .Where(v => v is not null)
                        .ToArray();

                    var items = opfXml.Descendants()
                        .Where(e => e.Name.LocalName == "item")
                        .ToDictionary(
                            e => e.Attribute("id")?.Value ?? string.Empty,
                            e => e.Attribute("href")?.Value ?? string.Empty,
                            StringComparer.OrdinalIgnoreCase);

                    var baseDir = Path.GetDirectoryName(rootFile.Replace('\\', '/')) ?? string.Empty;
                    foreach (var id in ids)
                    {
                        if (id is null || !items.TryGetValue(id, out var href)) continue;
                        var full = string.IsNullOrEmpty(baseDir) ? href : $"{baseDir}/{href}";
                        var entry = archive.GetEntry(full) ?? archive.Entries.FirstOrDefault(e =>
                            e.FullName.EndsWith(href, StringComparison.OrdinalIgnoreCase));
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

        foreach (var entry in ordered)
        {
            using var stream = entry.Open();
            var xml = XDocument.Load(stream);
            foreach (var text in xml.Descendants().Where(e => e.Name.LocalName == "p" ||
                                                             e.Name.LocalName == "h1" ||
                                                             e.Name.LocalName == "h2" ||
                                                             e.Name.LocalName == "h3" ||
                                                             e.Name.LocalName == "div"))
            {
                var value = string.Concat(text.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
                if (value.Length > 0)
                    sb.AppendLine(value);
            }
        }

        return sb.ToString().TrimEnd();
    }
}
