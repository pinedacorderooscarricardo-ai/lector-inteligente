using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Database;

/// <summary>Ejecuta una sentencia de escritura con parámetros en su propia conexión.</summary>
internal static class DatabaseCommand
{
    internal static void Execute(StorageConnectionFactory database, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var connection = database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
