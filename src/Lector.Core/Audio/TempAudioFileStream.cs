namespace Lector.Core.Audio;

/// <summary>
/// Stream de audio sobre un archivo temporal que se elimina automáticamente al
/// liberarse. Permite a los adaptadores nativos (Android) entregar un archivo
/// reproducible sin dejar temporales ilimitados: el número de instancias vivas
/// está acotado por la capacidad de la cola de pregeneración.
/// </summary>
public sealed class TempAudioFileStream : FileStream
{
    public TempAudioFileStream(string path)
        : base(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose)
    {
        FilePath = Path.GetFullPath(path);
    }

    /// <summary>Ruta del archivo mientras el stream está abierto.</summary>
    public string FilePath { get; }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        DeleteFile();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            DeleteFile();
    }

    private void DeleteFile()
    {
        try
        {
            if (File.Exists(FilePath))
                File.Delete(FilePath);
        }
        catch (IOException)
        {
            // El archivo puede estar en uso por el reproductor; se limpiará en el
            // Barrido inicial de la siguiente sesión.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort: nunca se propaga desde Dispose.
        }
    }

    /// <summary>Elimina temporales huérfanos de sesiones anteriores.</summary>
    public static int CleanupStale(string directory, string prefix, TimeSpan maxAge)
    {
        if (!Directory.Exists(directory))
            return 0;

        var removed = 0;
        var cutoff = DateTime.UtcNow - maxAge;
        foreach (var file in Directory.EnumerateFiles(directory, prefix + "*"))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < cutoff)
                {
                    info.Delete();
                    removed++;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }
}
