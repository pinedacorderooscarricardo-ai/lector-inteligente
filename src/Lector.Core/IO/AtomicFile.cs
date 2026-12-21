using System.Text;

namespace Lector.Core.IO;

/// <summary>
/// Escritura de archivos de texto sin dejar nunca el destino a medias: el
/// contenido se escribe y se descarga en un temporal de la misma carpeta y solo
/// después se sustituye el original con un único rename. Un fallo a mitad deja
/// intacto el archivo anterior y elimina el temporal.
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// Sustituye <paramref name="path"/> por <paramref name="contents"/> de forma
    /// atómica dentro del mismo volumen. Sin codificación explícita usa UTF-8 sin BOM.
    /// </summary>
    public static async Task WriteAllTextAsync(string path, string contents,
        Encoding? encoding = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(contents);
        encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Mismo directorio y nombre único: el rename final nunca cruza volúmenes
        // (File.Move entre volúmenes no es atómico) ni pisa un temporal ajeno.
        var temporaryPath = $"{fullPath}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true))
            await using (var writer = new StreamWriter(stream, encoding))
            {
                await writer.WriteAsync(contents.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                // Los datos deben estar en disco antes del rename: si se pierde
                // la máquina entre ambos pasos, el original sigue siendo válido.
                // No existe FlushToDiskAsync: el fsync va a un hilo del pool para
                // no bloquear (potencialmente el de UI) dentro de un método async.
                await Task.Run(() => stream.Flush(flushToDisk: true), CancellationToken.None)
                    .ConfigureAwait(false);
            }

            // En Windows MoveFileEx(REPLACE_EXISTING) y en Android rename(2):
            // ambos sustituyen de forma atómica dentro del mismo sistema de archivos.
            await ReplaceAsync(temporaryPath, fullPath, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    /// <summary>
    /// Sustituye el destino reintentando si otro escritor lo tiene abierto en ese
    /// instante (Windows devuelve acceso denegado durante el reemplazo ajeno).
    /// Cada reintento espera un poco más; agotados, el error se propaga.
    /// </summary>
    private static async Task ReplaceAsync(string source, string destination, CancellationToken ct)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            // Una cancelación previa no debe mover el destino ni una vez.
            ct.ThrowIfCancellationRequested();
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts &&
                ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
