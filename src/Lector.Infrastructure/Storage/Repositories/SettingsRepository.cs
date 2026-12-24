using System.Text.Json;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Repositories;

/// <summary>Preferencias clave/valor serializadas como JSON en la tabla Settings.</summary>
internal sealed class SettingsRepository
{
    private readonly StorageConnectionFactory _database;
    private readonly IDiagnosticsSink _diagnostics;

    internal SettingsRepository(StorageConnectionFactory database, IDiagnosticsSink diagnostics)
    {
        _database = database;
        _diagnostics = diagnostics;
    }

    // value admite null porque IPreferencesStore.SetAsync<T> no restringe T:
    // JsonSerializer.Serialize(null) persiste "null" y GetSetting<T> lo lee como default.
    internal void SetSettings(params (string Key, object? Value)[] values)
    {
        if (values.Length == 0)
            return;

        using var connection = _database.OpenConnection();
        // BEGIN IMMEDIATE: toma el bloqueo de escritura al inicio, con
        // busy_timeout esperando. Un BEGIN diferido que primero lee y luego
        // quiere escribir falla con "database is locked" sin esperar.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO Settings(Key, Value) VALUES($k, $v) ON CONFLICT(Key) DO UPDATE SET Value=$v";
        var key = command.Parameters.Add("$k", SqliteType.Text);
        var value = command.Parameters.Add("$v", SqliteType.Text);

        foreach (var (name, settingValue) in values)
        {
            key.Value = name;
            value.Value = JsonSerializer.Serialize(settingValue);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    internal T? GetSetting<T>(string key)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key=$k";
        command.Parameters.AddWithValue("$k", key);
        var value = command.ExecuteScalar() as string;
        if (value is null)
            return default;
        try
        {
            return JsonSerializer.Deserialize<T>(value);
        }
        catch (JsonException ex)
        {
            // Un valor corrupto en la base de datos no debe impedir que la
            // aplicación arranque: se trata como si la preferencia no existiera,
            // pero se registra la clave para poder diagnosticarlo. Nunca se
            // registra el valor: puede contener texto del usuario.
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"LocalStore.GetSetting: valor corrupto en la clave '{key}'; se usa el valor por defecto.", ex);
            return default;
        }
    }

    /// <summary>Elimina varias claves en una sola transacción.</summary>
    internal void DeleteSettings(params string[] keys)
    {
        if (keys.Length == 0)
            return;

        using var connection = _database.OpenConnection();
        // IMMEDIATE: el bloqueo se adquiere al empezar y busy_timeout puede esperar.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM Settings WHERE Key=$k";
        var key = command.Parameters.Add("$k", SqliteType.Text);

        foreach (var name in keys)
        {
            key.Value = name;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
