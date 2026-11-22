namespace Lector.Infrastructure.Documents;

/// <summary>
/// Importa documentos extrayendo texto real de cada formato. El archivo original
/// nunca se modifica: solo se abre en lectura. Los formatos no interpretables se
/// rechazan explícitamente en lugar de presentarse como compatibles.
/// </summary>
public static class DocumentImporter
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".log", ".json", ".xml", ".html", ".htm", ".css",
        ".py", ".js", ".ts", ".jsx", ".tsx", ".java", ".c", ".h", ".cpp", ".hpp", ".cs",
        ".php", ".sql", ".sh", ".bash", ".zsh", ".yml", ".yaml", ".ini", ".cfg"
    };

    private static readonly HashSet<string> StructuredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".epub", ".rtf"
    };

    public static bool IsSupported(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Path.GetExtension(path);
        return TextExtensions.Contains(extension) || StructuredExtensions.Contains(extension);
    }

    public static async Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("El documento no existe.", path);

        var extension = Path.GetExtension(path);
        if (!IsSupported(path))
            throw new NotSupportedException($"Formato no compatible: {extension}");

        string content;
        string format;

        if (TextExtensions.Contains(extension))
        {
            content = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            format = extension.TrimStart('.').ToLowerInvariant();
        }
        else
        {
            content = await ExtractStructuredAsync(path, extension, ct).ConfigureAwait(false);
            format = extension.TrimStart('.').ToLowerInvariant();
        }

        var isCode = TextExtensions.Contains(extension) &&
                     !new[] { ".txt", ".md", ".markdown", ".log" }
                         .Contains(extension, StringComparer.OrdinalIgnoreCase);

        return new ImportedDocument(Path.GetFullPath(path), Path.GetFileName(path), content, isCode, format);
    }

    private static async Task<string> ExtractStructuredAsync(string path, string extension, CancellationToken ct)
    {
        if (extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            var raw = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var text = RtfTextExtractor.Extract(raw);
            if (text.Length == 0)
                throw new InvalidDataException("El RTF no contiene texto extraíble.");
            return text;
        }

        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => ZipTextExtractor.ExtractDocx(path), ct).ConfigureAwait(false);

        if (extension.Equals(".epub", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => ZipTextExtractor.ExtractEpub(path), ct).ConfigureAwait(false);

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            var text = await Task.Run(() => PdfTextExtractor.Extract(bytes), ct).ConfigureAwait(false);
            if (text.Length == 0)
                throw new InvalidDataException(
                    "No se pudo extraer texto del PDF (puede ser un escaneo de imágenes o estar cifrado).");
            return text;
        }

        throw new NotSupportedException($"Formato no compatible: {extension}");
    }
}

/// <summary>Documento importado. <c>Format</c> identifica el extractor utilizado.</summary>
public sealed record ImportedDocument(string Path, string Title, string Content, bool IsCode,
    string Format = "text");
