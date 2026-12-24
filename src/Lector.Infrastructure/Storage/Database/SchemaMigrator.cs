using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Database;

/// <summary>
/// Esquema versionado del almacén: comprobación de integridad, lectura de
/// <c>user_version</c> y migraciones aditivas paso a paso. Cada paso y su
/// versión comparten transacción; si uno falla, ambos revierten.
/// </summary>
internal static class SchemaMigrator
{
    internal static bool IsCorruption(Exception ex) =>
        ex is DatabaseCorruptionException ||
        ex is SqliteException { SqliteErrorCode: 11 or 26 };

    internal static void VerifyIntegrity(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        var result = command.ExecuteScalar() as string;
        if (!string.Equals(result, "ok", StringComparison.Ordinal))
            throw new DatabaseCorruptionException(
                $"La verificación de integridad de SQLite falló: {result ?? "sin resultado"}.");
    }

    internal static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal static void Apply(SqliteConnection connection, int fromVersion)
    {
        for (var target = fromVersion + 1; target <= LocalStore.CurrentSchemaVersion; target++)
        {
            using var transaction = connection.BeginTransaction(deferred: false);
            Migrate(connection, transaction, target);
            using (var version = connection.CreateCommand())
            {
                version.Transaction = transaction;
                version.CommandText = $"PRAGMA user_version={target};";
                version.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>
    /// Un paso por versión destino. Idempotentes y aditivos: nunca eliminan datos
    /// existentes, para que repetirlos tras una copia restaurada no destruya nada.
    /// </summary>
    private static void Migrate(SqliteConnection connection,
        SqliteTransaction transaction, int targetVersion)
    {
        var sql = targetVersion switch
        {
            1 => """
                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS VoiceProfiles (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    VoiceId TEXT NOT NULL,
                    EngineId TEXT NOT NULL,
                    Rate REAL NOT NULL,
                    Volume REAL NOT NULL,
                    Pitch REAL NOT NULL
                );
                """,
            2 => """
                CREATE TABLE IF NOT EXISTS ReadingHistory (
                    Id TEXT PRIMARY KEY,
                    Title TEXT NOT NULL,
                    SourcePath TEXT NOT NULL,
                    Format TEXT NOT NULL,
                    IsCode INTEGER NOT NULL,
                    AddedAtUtc INTEGER NOT NULL
                );
                """,
            3 => """
                CREATE INDEX IF NOT EXISTS IX_ReadingHistory_AddedAtUtc
                    ON ReadingHistory(AddedAtUtc DESC);
                CREATE INDEX IF NOT EXISTS IX_ReadingHistory_SourcePath
                    ON ReadingHistory(SourcePath);
                """,
            _ => throw new InvalidOperationException(
                $"No hay migración definida para la versión {targetVersion}.")
        };

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>Corrupción detectada por quick_check (SQLite no lanza por sí solo).</summary>
    private sealed class DatabaseCorruptionException : Exception
    {
        public DatabaseCorruptionException(string message) : base(message) { }
    }
}
