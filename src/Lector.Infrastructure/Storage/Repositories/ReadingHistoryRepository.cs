using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Storage.Repositories;

/// <summary>Historial de documentos leídos, acotado y deduplicado por ruta.</summary>
internal sealed class ReadingHistoryRepository
{
    private readonly StorageConnectionFactory _database;
    private readonly IDiagnosticsSink _diagnostics;

    internal ReadingHistoryRepository(StorageConnectionFactory database, IDiagnosticsSink diagnostics)
    {
        _database = database;
        _diagnostics = diagnostics;
    }

    internal void Add(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.SourcePath);

        using var connection = _database.OpenConnection();
        // IMMEDIATE: varias escrituras concurrentes esperan su turno con
        // busy_timeout en lugar de fallar por "database is locked".
        using var transaction = connection.BeginTransaction(deferred: false);

        // Misma ruta = mismo documento: se refresca su posición, no se duplica.
        // NOCASE: en Windows «C:\Docs\a.txt» y «c:\docs\A.txt» son el mismo archivo.
        using (var dedupe = connection.CreateCommand())
        {
            dedupe.Transaction = transaction;
            dedupe.CommandText = "DELETE FROM ReadingHistory WHERE SourcePath = $path COLLATE NOCASE";
            dedupe.Parameters.AddWithValue("$path", entry.SourcePath);
            dedupe.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO ReadingHistory(Id, Title, SourcePath, Format, IsCode, AddedAtUtc)
                VALUES($id, $t, $p, $f, $c, $a)
                """;
            insert.Parameters.AddWithValue("$id", entry.Id);
            insert.Parameters.AddWithValue("$t", entry.Title);
            insert.Parameters.AddWithValue("$p", entry.SourcePath);
            insert.Parameters.AddWithValue("$f", entry.Format);
            insert.Parameters.AddWithValue("$c", entry.IsCode ? 1 : 0);
            insert.Parameters.AddWithValue("$a", entry.AddedAtUtcTicks);
            insert.ExecuteNonQuery();
        }

        using (var trim = connection.CreateCommand())
        {
            trim.Transaction = transaction;
            trim.CommandText = """
                DELETE FROM ReadingHistory WHERE Id NOT IN (
                    SELECT Id FROM ReadingHistory ORDER BY AddedAtUtc DESC LIMIT $max)
                """;
            trim.Parameters.AddWithValue("$max", LocalStore.MaxReadingHistoryEntries);
            trim.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    internal IReadOnlyList<ReadingHistoryEntry> Get(int limit)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Title, SourcePath, Format, IsCode, AddedAtUtc
            FROM ReadingHistory ORDER BY AddedAtUtc DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var reader = command.ExecuteReader();
        var result = new List<ReadingHistoryEntry>();
        while (reader.Read())
        {
            // Misma validación por tipo almacenado que en GetProfiles: una fila
            // corrupta se descarta sola sin impedir cargar el resto.
            if (reader.GetValue(0) is not string id ||
                reader.GetValue(1) is not string title ||
                reader.GetValue(2) is not string path ||
                reader.GetValue(3) is not string format ||
                reader.GetValue(4) is not long isCode ||
                reader.GetValue(5) is not long addedAtUtc)
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    "LocalStore.GetReadingHistory: fila con tipos inesperados descartada.");
                continue;
            }

            result.Add(new ReadingHistoryEntry(id, title, path, format, isCode != 0, addedAtUtc));
        }

        return result;
    }

    internal bool Delete(string entryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ReadingHistory WHERE Id = $id";
        command.Parameters.AddWithValue("$id", entryId);
        return command.ExecuteNonQuery() > 0;
    }

    internal void Clear() => DatabaseCommand.Execute(_database, "DELETE FROM ReadingHistory");
}
