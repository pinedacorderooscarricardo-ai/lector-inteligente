using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Lector.Shared.Models;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Repositories;

/// <summary>Perfiles de voz persistidos en la tabla VoiceProfiles.</summary>
internal sealed class VoiceProfileRepository
{
    private readonly StorageConnectionFactory _database;
    private readonly IDiagnosticsSink _diagnostics;

    internal VoiceProfileRepository(StorageConnectionFactory database, IDiagnosticsSink diagnostics)
    {
        _database = database;
        _diagnostics = diagnostics;
    }

    internal void Save(VoiceProfile profile) =>
        DatabaseCommand.Execute(_database, """
            INSERT INTO VoiceProfiles(Id, Name, VoiceId, EngineId, Rate, Volume, Pitch)
            VALUES($id, $n, $v, $e, $r, $vo, $p)
            ON CONFLICT(Id) DO UPDATE SET Name=$n, VoiceId=$v, EngineId=$e, Rate=$r, Volume=$vo, Pitch=$p
            """,
            ("$id", profile.Id), ("$n", profile.Name), ("$v", profile.VoiceId),
            ("$e", profile.EngineId), ("$r", profile.Rate), ("$vo", profile.Volume), ("$p", profile.Pitch));

    internal IReadOnlyList<VoiceProfile> GetAll()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, VoiceId, EngineId, Rate, Volume, Pitch FROM VoiceProfiles";
        using var reader = command.ExecuteReader();
        var result = new List<VoiceProfile>();
        while (reader.Read())
        {
            // Validación por tipo almacenado, no solo por excepción: en SQLite
            // una afinidad REAL puede guardar texto, y GetDouble sobre ese
            // texto devuelve 0 en silencio en vez de lanzar. Una fila corrupta
            // (NULL, texto donde va un número, NaN) se descarta sola sin
            // impedir cargar el resto de perfiles ni arrancar la aplicación.
            if (reader.GetValue(0) is not string id ||
                reader.GetValue(1) is not string name ||
                reader.GetValue(2) is not string voiceId ||
                reader.GetValue(3) is not string engineId ||
                !TryReadFiniteDouble(reader, 4, out var rate) ||
                !TryReadFiniteDouble(reader, 5, out var volume) ||
                !TryReadFiniteDouble(reader, 6, out var pitch))
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    "LocalStore.GetProfiles: fila con tipos inesperados descartada.");
                continue;
            }

            // Un perfil con rangos fuera de límite (Rate=999, nombre vacío…) es
            // tan inaplicable como una fila con tipos corruptos: se descarta al
            // leer para que no llegue a la lista ni se pueda re-persistir.
            var profile = new VoiceProfile(id, name, voiceId, engineId, rate, volume, pitch);
            try
            {
                Voice.VoicePersistence.ValidateProfile(profile);
            }
            catch (ArgumentException)
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    "LocalStore.GetProfiles: fila fuera de rango descartada.");
                continue;
            }

            result.Add(profile);
        }
        return result;
    }

    private static bool TryReadFiniteDouble(SqliteDataReader reader, int ordinal, out double value)
    {
        switch (reader.GetValue(ordinal))
        {
            case double d when double.IsFinite(d):
                value = d;
                return true;
            case long l:
                value = l;
                return true;
            case int i:
                value = i;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    internal void Delete(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        DatabaseCommand.Execute(_database, "DELETE FROM VoiceProfiles WHERE Id=$id", ("$id", profileId));
    }
}
