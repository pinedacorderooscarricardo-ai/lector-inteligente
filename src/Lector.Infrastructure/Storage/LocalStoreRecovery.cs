using System.Globalization;
using Lector.Core.Abstractions;

namespace Lector.Infrastructure.Storage;

/// <summary>
/// Aparta, sin borrar, la base de datos que no se puede abrir con la clave actual
/// y sus archivos asociados (WAL, diario, testigo de clave y copias) para que el
/// siguiente arranque cree un almacén nuevo. Todo queda junto en una carpeta
/// <c>lector.db.keymismatch-&lt;fecha&gt;</c> junto a la base original, por si el
/// usuario recupera la clave y quiere volver a sus datos.
/// </summary>
public sealed class LocalStoreRecovery : IStorageRecovery
{
    private readonly string _databasePath;
    private readonly IDiagnosticsSink? _diagnostics;

    public LocalStoreRecovery(string databasePath, IDiagnosticsSink? diagnostics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        _diagnostics = diagnostics;
    }

    public string QuarantineUnreadableStore()
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("La ruta del almacén no tiene carpeta.");

        // Cerrar el pool primero: al soltar las conexiones, SQLite puede
        // checkpoint-ear y retirar -wal/-shm; enumerar después evita mover un
        // archivo que acaba de desaparecer.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var fileName = Path.GetFileName(_databasePath);
        // La base va primero: si está bloqueada por otro proceso, se falla antes
        // de haber movido ningún otro archivo.
        var files = EnumerateStoreFiles(directory, fileName).Where(File.Exists).ToList();
        if (files.Count == 0)
            return string.Empty;

        var destination = CreateQuarantineDirectory(directory, fileName);
        var moved = new List<(string Source, string Destination)>();
        try
        {
            foreach (var source in files)
            {
                if (!File.Exists(source))
                    continue;
                var target = Path.Combine(destination, Path.GetFileName(source));
                File.Move(source, target, overwrite: false);
                moved.Add((source, target));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ante un fallo a medias se intenta devolver lo ya movido a su sitio;
            // si no se puede, se conserva apartado (nunca se borra para deshacer).
            RollBack(moved, destination);
            throw;
        }

        if (moved.Count == 0)
        {
            TryDeleteEmptyDirectory(destination);
            return string.Empty;
        }

        _diagnostics?.Log(DiagnosticLevel.Warning, nameof(LocalStoreRecovery),
            $"Almacén apartado sin borrar en '{destination}' ({moved.Count} archivos).");
        return destination;
    }

    private static IEnumerable<string> EnumerateStoreFiles(string directory, string fileName)
    {
        var databasePath = Path.Combine(directory, fileName);
        yield return databasePath;
        yield return databasePath + "-wal";
        yield return databasePath + "-shm";
        yield return databasePath + "-journal";
        yield return databasePath + LocalStore.KeyCheckSuffix;

        string[] backups;
        try
        {
            backups = Directory.GetFiles(directory, fileName + ".bak-*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            backups = Array.Empty<string>();
        }

        foreach (var backup in backups.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
            yield return backup;
    }

    private static string CreateQuarantineDirectory(string directory, string fileName)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(directory, $"{fileName}.keymismatch-{stamp}");
        for (var attempt = 2; Directory.Exists(candidate); attempt++)
            candidate = Path.Combine(directory, $"{fileName}.keymismatch-{stamp}-{attempt}");
        return Directory.CreateDirectory(candidate).FullName;
    }

    private static void RollBack(List<(string Source, string Destination)> moved, string directory)
    {
        for (var i = moved.Count - 1; i >= 0; i--)
        {
            var (source, destination) = moved[i];
            try
            {
                if (File.Exists(destination) && !File.Exists(source))
                    File.Move(destination, source, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Se conserva el archivo apartado: no se borra para "deshacer".
            }
        }

        try
        {
            TryDeleteEmptyDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string directory)
    {
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }
}
