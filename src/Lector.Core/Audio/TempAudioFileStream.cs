namespace Lector.Core.Audio;

/// <summary>
/// Stream de audio sobre un archivo temporal que se elimina automáticamente al
/// liberarse. Permite a los adaptadores nativos (Android) entregar un archivo
/// reproducible sin dejar temporales ilimitados: el número de instancias vivas
/// está acotado por la capacidad de la cola de pregeneración.
/// </summary>
public sealed class TempAudioFileStream : FileStream
{
    private static int _activeCount;
    private static long _activeBytes;
    private int _accounted;
    private long _sizeBytes;

    public TempAudioFileStream(string path)
        : base(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose)
    {
        FilePath = Path.GetFullPath(path);
        long size = 0;
        try { size = new FileInfo(FilePath).Length; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (Interlocked.Exchange(ref _accounted, 1) == 0)
        {
            _sizeBytes = Math.Max(0, size);
            Interlocked.Increment(ref _activeCount);
            Interlocked.Add(ref _activeBytes, _sizeBytes);
        }
    }

    /// <summary>Ruta del archivo mientras el stream está abierto.</summary>
    public string FilePath { get; }

    /// <summary>Número de temporales vivos en este proceso (diagnóstico de memoria/disco).</summary>
    public static int ActiveCount => Volatile.Read(ref _activeCount);

    /// <summary>Bytes totales de temporales vivos en este proceso.</summary>
    public static long ActiveBytes => Volatile.Read(ref _activeBytes);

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
        ReleaseAccounting();
        try
        {
            if (File.Exists(FilePath))
                File.Delete(FilePath);
        }
        catch (IOException)
        {
            // El archivo puede estar en uso por el reproductor; DeleteOnClose y el
            // barrido de temporales huérfanos al iniciar la sesión lo terminan limpiando.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort: nunca se propaga desde Dispose.
        }
    }

    private void ReleaseAccounting()
    {
        if (Interlocked.Exchange(ref _accounted, 0) != 1)
            return;
        Interlocked.Decrement(ref _activeCount);
        Interlocked.Add(ref _activeBytes, -_sizeBytes);
    }

    /// <summary>Elimina temporales huérfanos de sesiones anteriores.</summary>
    public static int CleanupStale(string directory, string prefix, TimeSpan maxAge)
    {
        if (!Directory.Exists(directory))
            return 0;

        var removed = 0;
        var cutoff = DateTime.UtcNow - maxAge;
        try
        {
            // La enumeración también puede fallar (directorio retirado o sin
            // permisos entre el Exists y el recorrido): es un barrido de
            // mantenimiento, nunca debe tumbar al llamador.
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
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return removed;
    }
}
