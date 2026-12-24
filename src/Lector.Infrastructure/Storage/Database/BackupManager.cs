using System.Globalization;
using Lector.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Database;

/// <summary>
/// Copias de seguridad rotadas, restauración tras corrupción y cuarentena de
/// archivos dañados. Ningún fallo de copia impide abrir el almacén: se registra
/// y se sigue con la base actual.
/// </summary>
internal sealed class BackupManager
{
    private static readonly TimeSpan BackupInterval = TimeSpan.FromHours(24);

    private readonly string _databasePath;
    private readonly StorageConnectionFactory _database;
    private readonly IDiagnosticsSink _diagnostics;

    internal BackupManager(string databasePath, StorageConnectionFactory database,
        IDiagnosticsSink diagnostics)
    {
        _databasePath = databasePath;
        _database = database;
        _diagnostics = diagnostics;
    }

    internal IReadOnlyList<string> EnumerateBackups()
    {
        try
        {
            var directory = Path.GetDirectoryName(_databasePath);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return Array.Empty<string>();
            return Directory
                .EnumerateFiles(directory, Path.GetFileName(_databasePath) + ".bak-*")
                .ToArray();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    internal bool TryQuarantineCorruptDatabase()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var moved = false;
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var source = _databasePath + suffix;
                if (!File.Exists(source))
                    continue;
                File.Move(source, $"{_databasePath}.corrupt-{stamp}{suffix}", overwrite: false);
                moved = suffix.Length == 0;
            }

            return moved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"No se pudo apartar la base corrupta: {ex.Message}", ex);
            return false;
        }
    }

    internal void CreateBackupIfDue(SqliteConnection connection)
    {
        try
        {
            var newest = EnumerateBackups()
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is not null &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(newest) < BackupInterval)
                return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si ni se puede consultar la fecha, se intenta la copia igualmente.
        }
        CreateBackup(connection, "diaria");
    }

    /// <summary>
    /// Copia consistente de la base (<c>VACUUM INTO</c>) y rotación acotada. Un
    /// fallo de copia nunca impide abrir la aplicación: solo se registra.
    /// </summary>
    internal void CreateBackup(SqliteConnection connection, string reason)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var destination = $"{_databasePath}.bak-{stamp}";
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO $path";
            command.Parameters.AddWithValue("$path", destination);
            command.ExecuteNonQuery();
            RotateBackups();
            _diagnostics.Log(DiagnosticLevel.Information, nameof(LocalStore),
                $"Copia de seguridad {reason} creada: {Path.GetFileName(destination)}.");
        }
        catch (Exception ex) when (ex is SqliteException
            or IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(destination))
                    File.Delete(destination);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"No se pudo crear la copia de seguridad: {ex.Message}", ex);
        }
    }

    private void RotateBackups()
    {
        foreach (var old in EnumerateBackups()
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Skip(LocalStore.MaxBackups))
        {
            try
            {
                File.Delete(old);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal bool TryRestoreNewestValidBackup()
    {
        foreach (var backup in EnumerateBackups().OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (!IsValidDatabase(backup))
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    $"La copia {Path.GetFileName(backup)} no supera la verificación; se prueba otra.");
                continue;
            }

            try
            {
                File.Copy(backup, _databasePath, overwrite: false);
                _diagnostics.Log(DiagnosticLevel.Information, nameof(LocalStore),
                    $"Base de datos restaurada desde {Path.GetFileName(backup)}.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    $"No se pudo restaurar {Path.GetFileName(backup)}: {ex.Message}", ex);
            }
        }
        return false;
    }

    internal bool IsValidDatabase(string path)
    {
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            // Una copia cifrada solo se puede validar con la misma clave; una
            // anterior al cifrado (en claro) se valida sin ella.
            if (_database.Key is not null && !StorageFiles.IsPlaintextDatabase(path))
                _database.ApplyKey(connection);
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            return string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is SqliteException
            or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Borra las copias internas (de seguridad y en cuarentena) anteriores al
    /// cifrado: conservarían en claro justo los datos que se acaban de cifrar.
    /// Se regeneran solas en las próximas aperturas.
    /// </summary>
    internal void DeletePlaintextCopies()
    {
        var deleted = 0;
        foreach (var path in EnumerateBackups().Concat(EnumerateQuarantined()).ToArray())
        {
            if (StorageFiles.TryDeleteFile(path))
                deleted++;
        }

        if (deleted > 0)
            _diagnostics.Log(DiagnosticLevel.Information, nameof(LocalStore),
                $"Se borraron {deleted} copias internas en claro tras cifrar la base de datos.");
    }

    /// <summary>
    /// Borra las copias de seguridad: conservan el historial que el usuario acaba
    /// de eliminar y se regeneran en la próxima apertura. Un fallo al borrar una
    /// copia no deshace el borrado pedido: solo se registra.
    /// </summary>
    internal void DeleteBackups()
    {
        foreach (var backup in EnumerateBackups())
        {
            try
            {
                File.Delete(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    $"No se pudo borrar la copia {Path.GetFileName(backup)}: {ex.Message}", ex);
            }
        }
    }

    private IEnumerable<string> EnumerateQuarantined()
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(directory,
                Path.GetFileName(_databasePath) + ".corrupt-*").ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }
}
