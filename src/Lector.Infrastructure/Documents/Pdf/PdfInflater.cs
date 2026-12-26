using System.IO.Compression;
using Lector.Infrastructure.Documents;

namespace Lector.Infrastructure.Documents.Pdf;

/// <summary>
/// Descompresión FlateDecode con topes: ningún flujo puede superar el límite de
/// descompresión y cada byte leído se cobra al presupuesto global de importación.
/// La usan la fachada (flujos de contenido), el índice de objetos (/ObjStm) y el
/// catálogo de fuentes (/ToUnicode).
/// </summary>
internal static class PdfInflater
{
    private const long MaxDecompressedBytes = 50L * 1024 * 1024;

    internal static byte[] Inflate(byte[] data, ImportBudget budget)
    {
        using var input = new MemoryStream(data);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81_920];
        long total = 0;
        while (true)
        {
            var read = zlib.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            total += read;
            if (total > MaxDecompressedBytes)
                throw new InvalidDataException("El flujo comprimido supera el límite de descompresión.");
            // La descompresión también paga el presupuesto global: muchos flujos
            // de 50 MB (cuyo texto no se emite) no pueden consumir CPU y memoria
            // sin tope aunque cada uno respete el límite individual.
            budget.Charge(read);
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
