namespace Lector.Infrastructure.Storage;

/// <summary>
/// Operaciones de archivo compartidas por el cifrado y las copias de seguridad del
/// almacén. Todas tratan los fallos de E/S como resultado, nunca como excepción,
/// salvo donde el llamador deba decidir.
/// </summary>
internal static class StorageFiles
{
    internal static bool TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Archivo SQLite en claro (o aún vacío): su cabecera es reconocible.</summary>
    internal static bool IsPlaintextDatabase(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite);
            if (stream.Length == 0)
                return true;
            Span<byte> header = stackalloc byte[16];
            return stream.Read(header) == header.Length &&
                   header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
