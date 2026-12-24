using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Security;

/// <summary>
/// Cifra en el formato SQLCipher 4 una base que aún estaba en claro, sin perder
/// datos: trabaja sobre una copia temporal, la verifica y solo entonces sustituye
/// el original. Las copias internas en claro se borran después.
/// </summary>
internal static class StoreEncryption
{
    internal static void EncryptExistingDatabase(StorageConnectionFactory database,
        BackupManager backups, IDiagnosticsSink diagnostics)
    {
        diagnostics.Log(DiagnosticLevel.Information, nameof(LocalStore),
            "La base de datos no está cifrada: se cifra con la clave del almacén.");

        // Un WAL pendiente contiene escrituras que la conversión debe incluir.
        using (var plain = new SqliteConnection(database.ConnectionString))
        {
            plain.Open();
            using var checkpoint = plain.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }

        var encryptedPath = database.DatabasePath + ".encrypted";
        StorageFiles.TryDeleteFile(encryptedPath);

        // Se cifra una copia: si algo falla, el original en claro sigue intacto.
        File.Copy(database.DatabasePath, encryptedPath, overwrite: false);
        try
        {
            var destination = new SqliteConnectionStringBuilder
            {
                DataSource = encryptedPath
            }.ToString();
            using (var encrypted = new SqliteConnection(destination))
            {
                encrypted.Open();
                // Cifrar una base en claro con rekey exige salir de WAL.
                using (var journal = encrypted.CreateCommand())
                {
                    journal.CommandText = "PRAGMA journal_mode=DELETE;";
                    journal.ExecuteNonQuery();
                }

                using var rekey = encrypted.CreateCommand();
                // Mismo formato que al abrir: SQLCipher 4 con clave cruda.
                rekey.CommandText =
                    $"PRAGMA cipher = 'sqlcipher{{legacy=4}}'; PRAGMA rekey = \"x'{Convert.ToHexString(database.Key!)}'\";";
                rekey.ExecuteNonQuery();
            }

            if (!backups.IsValidDatabase(encryptedPath))
            {
                throw new InvalidOperationException(
                    "El cifrado de la base de datos no superó la verificación; se conserva la original sin cifrar.");
            }

            SqliteConnection.ClearAllPools();
            // Los sidecars del WAL en claro quedarían junto a la base cifrada.
            foreach (var suffix in new[] { "-wal", "-shm" })
                StorageFiles.TryDeleteFile(database.DatabasePath + suffix);
            File.Move(encryptedPath, database.DatabasePath, overwrite: true);
            backups.DeletePlaintextCopies();
        }
        catch
        {
            StorageFiles.TryDeleteFile(encryptedPath);
            throw;
        }
    }
}
