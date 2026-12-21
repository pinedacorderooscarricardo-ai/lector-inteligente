using System.Text;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Importa documentos extrayendo texto real de cada formato. El archivo original
/// nunca se modifica: solo se abre en lectura. Los formatos no interpretables se
/// rechazan explícitamente en lugar de presentarse como compatibles.
/// </summary>
public static class DocumentImporter
{
    /// <summary>Límite de entrada para evitar OOM con documentos manipulados.</summary>
    public const long MaxDocumentBytes = 50L * 1024 * 1024;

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

    public static async Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default,
        ImportBudget? budget = null)
    {
        budget ??= new ImportBudget();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("El documento no existe.", path);

        var extension = Path.GetExtension(path);
        if (!IsSupported(path))
            throw new NotSupportedException($"Formato no compatible: {extension}");

        var length = new FileInfo(path).Length;
        if (length > MaxDocumentBytes)
            throw new InvalidDataException(
                $"El documento supera el límite de {MaxDocumentBytes / (1024 * 1024)} MB.");

        string content;
        string format;

        if (TextExtensions.Contains(extension))
        {
            content = await ReadTextAsync(path, ct, budget).ConfigureAwait(false);
            format = extension.TrimStart('.').ToLowerInvariant();
        }
        else
        {
            content = await ExtractStructuredAsync(path, extension, ct, budget).ConfigureAwait(false);
            format = extension.TrimStart('.').ToLowerInvariant();
        }

        // Un documento sin texto no es una importación válida en ningún formato:
        // antes solo RTF y PDF lo rechazaban y el editor se sobrescribía con "".
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("El documento no contiene texto extraíble.");

        var isCode = TextExtensions.Contains(extension) &&
                     !new[] { ".txt", ".md", ".markdown", ".log" }
                         .Contains(extension, StringComparer.OrdinalIgnoreCase);

        return new ImportedDocument(Path.GetFullPath(path), Path.GetFileName(path), content, isCode, format);
    }

    /// <summary>
    /// Respeta el BOM (UTF-8, UTF-16 LE/BE y UTF-32 LE/BE); sin BOM usa UTF-8
    /// estricto y, si los bytes no son UTF-8 válido, Windows-1252, que es lo que
    /// suelen usar los .txt creados en Windows.
    /// </summary>
    private static async Task<string> ReadTextAsync(string path, CancellationToken ct, ImportBudget budget)
    {
        var bytes = await ReadBoundedAsync(path, MaxDocumentBytes, ct).ConfigureAwait(false);
        string text;

        // UTF-32 LE empieza por FF FE 00 00: hay que comprobarlo antes que UTF-16 LE.
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
            text = Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        else if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            text = new UTF32Encoding(bigEndian: true, byteOrderMark: true)
                .GetString(bytes, 4, bytes.Length - 4);
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        else
        {
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                text = Encoding.GetEncoding(1252).GetString(bytes);
            }
        }

        var normalized = text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        // El decodificador ya entrega la cadena completa: se carga sin copiarla.
        return BudgetStringBuilder.ChargeMaterialized(budget, normalized);
    }

    private static async Task<string> ExtractStructuredAsync(string path, string extension,
        CancellationToken ct, ImportBudget budget)
    {
        if (extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            // Un RTF conforme es ASCII (los no-ASCII van como \'hh o \uN), pero
            // hay generadores que escriben UTF-8 literal y otros que dejan bytes
            // en la página de códigos declarada. Se lee en bytes: UTF-8 estricto
            // si es válido; si no, Latin-1 sin pérdida (byte = carácter), que el
            // extractor interpreta según \ansicpg. Leer con el UTF-8 por defecto
            // convertiría esos bytes en U+FFFD de forma silenciosa e irreversible.
            var bytes = await ReadBoundedAsync(path, MaxDocumentBytes, ct).ConfigureAwait(false);
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            string raw;
            bool rawBytes;
            try
            {
                raw = new UTF8Encoding(false, throwOnInvalidBytes: true)
                    .GetString(bytes, offset, bytes.Length - offset);
                // UTF-8 válido: los caracteres altos ya son Unicode; el extractor
                // los emite tal cual en vez de reinterpretarlos como bytes de la
                // página declarada (lo que los destruiría, p. ej. en cp932).
                rawBytes = false;
            }
            catch (DecoderFallbackException)
            {
                raw = Encoding.Latin1.GetString(bytes, offset, bytes.Length - offset);
                // Latin-1: los bytes >= 0x80 llegan como U+0080..U+00FF y el
                // extractor los trata como bytes de la página declarada.
                rawBytes = true;
            }

            var text = RtfTextExtractor.Extract(raw, budget, rawBytes, ct);
            if (text.Length == 0)
                throw new InvalidDataException("El RTF no contiene texto extraíble.");
            return text;
        }

        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => ZipTextExtractor.ExtractDocx(path, budget, ct), ct).ConfigureAwait(false);

        if (extension.Equals(".epub", StringComparison.OrdinalIgnoreCase))
            return await Task.Run(() => ZipTextExtractor.ExtractEpub(path, budget, ct), ct).ConfigureAwait(false);

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = await ReadBoundedAsync(path, MaxDocumentBytes, ct).ConfigureAwait(false);
            var text = await Task.Run(() => PdfTextExtractor.Extract(bytes, budget, ct), ct).ConfigureAwait(false);
            if (text.Length == 0)
                throw new InvalidDataException(
                    "No se pudo extraer texto del PDF (puede ser un escaneo de imágenes o estar cifrado).");
            return text;
        }

        throw new NotSupportedException($"Formato no compatible: {extension}");
    }

    /// <summary>
    /// Lee el archivo completo con el tope aplicado a los bytes leídos, no solo
    /// al tamaño observado antes: entre <see cref="FileInfo.Length"/> y la
    /// lectura el archivo puede crecer o ser sustituido, y un ReadAllBytes ciego
    /// reservaría toda su memoria. Falla con <see cref="InvalidDataException"/>
    /// al superar <paramref name="maxBytes"/>.
    /// </summary>
    internal static async Task<byte[]> ReadBoundedAsync(string path, long maxBytes,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, bufferSize: 81_920, useAsync: true);
        using var output = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maxBytes)
                throw new InvalidDataException(
                    $"El documento supera el límite de {DescribeLimit(maxBytes)}.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string DescribeLimit(long maxBytes) => maxBytes >= 1024 * 1024
        ? $"{maxBytes / (1024 * 1024)} MB"
        : $"{maxBytes} bytes";
}
