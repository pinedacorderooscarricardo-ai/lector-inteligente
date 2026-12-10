using System.Diagnostics;
using System.Text.Json;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Storage;

/// <summary>Almacenamiento local SQLite para ajustes, perfiles, historial y posiciones.</summary>
public sealed class LocalStore : IDisposable
{
    private const int BusyTimeoutMilliseconds = 5_000;
    // Esquema actual (v1: Settings/Documents/VoiceProfiles tal como se crean).
    // Subir la versión exige una migración explícita e idempotente en Initialize.
    private const int CurrentSchemaVersion = 1;
    private readonly string _connectionString;
    private readonly string _databasePath;

    public LocalStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // El constructor escapa ';' y otros caracteres especiales de la ruta:
        // una interpolación directa permitiría alterar las propiedades de conexión.
        _connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            // Espera acotada cuando otra conexión mantiene el bloqueo de escritura,
            // en lugar de fallar de inmediato con "database is locked".
            DefaultTimeout = BusyTimeoutMilliseconds / 1000
        }.ToString();

        try
        {
            Initialize();
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // Una base corrupta (archivo truncado, escritura interrumpida) no
            // debe impedir arrancar: se pone en cuarentena —no se borra— y se
            // crea una vacía. Si no se puede apartar (p. ej. bloqueada por otro
            // proceso), el error original se propaga tal cual.
            Trace.WriteLine($"LocalStore: {ex.Message} Se intentará recuperar la base de datos.");
            if (!TryQuarantineCorruptDatabase())
                throw;
            Initialize();
        }
    }

    private bool TryQuarantineCorruptDatabase()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss");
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
            Trace.WriteLine($"LocalStore: no se pudo apartar la base corrupta: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Abre una conexión con el timeout de bloqueo configurado. Cada operación usa su
    /// propia conexión (el pool de SQLite las reutiliza); centralizar la apertura evita
    /// que una ruta nueva olvide los PRAGMA de convivencia entre lectores y escritores.
    /// </summary>
    private Microsoft.Data.Sqlite.SqliteConnection OpenConnection()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout={BusyTimeoutMilliseconds};";
        command.ExecuteNonQuery();
        return connection;
    }

    private void Initialize()
    {
        using var connection = OpenConnection();
        // WAL permite leer mientras se escribe y reduce los bloqueos entre las
        // conexiones cortas que usa la aplicación. Es persistente en el archivo.
        using (var journal = connection.CreateCommand())
        {
            journal.CommandText = "PRAGMA journal_mode=WAL;";
            journal.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Documents (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Path TEXT NOT NULL UNIQUE,
                Title TEXT NOT NULL,
                LastPosition INTEGER NOT NULL DEFAULT 0,
                AddedAt TEXT NOT NULL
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
            """;
        command.ExecuteNonQuery();

        // Versionado mínimo e idempotente: una base anterior a 1 se marca como
        // v1 sin tocar sus datos; reabrirla no cambia nada más.
        using var versionProbe = connection.CreateCommand();
        versionProbe.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(versionProbe.ExecuteScalar());
        if (version < CurrentSchemaVersion)
        {
            using var versionSet = connection.CreateCommand();
            versionSet.CommandText = $"PRAGMA user_version={CurrentSchemaVersion};";
            versionSet.ExecuteNonQuery();
        }
    }

    // value admite null porque IPreferencesStore.SetAsync<T> no restringe T:
    // JsonSerializer.Serialize(null) persiste "null" y GetSetting<T> lo lee como default.
    public void SetSetting(string key, object? value) => SetSettings((key, value));

    /// <summary>
    /// Escribe varias claves en una sola transacción: o se aplican todas o ninguna.
    /// Evita que un fallo a mitad deje, por ejemplo, DefaultVoiceId sin su motor.
    /// </summary>
    public void SetSettings(params (string Key, object? Value)[] values)
    {
        if (values.Length == 0)
            return;

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO Settings(Key, Value) VALUES($k, $v) ON CONFLICT(Key) DO UPDATE SET Value=$v";
        var key = command.Parameters.Add("$k", Microsoft.Data.Sqlite.SqliteType.Text);
        var value = command.Parameters.Add("$v", Microsoft.Data.Sqlite.SqliteType.Text);

        foreach (var (name, settingValue) in values)
        {
            key.Value = name;
            value.Value = JsonSerializer.Serialize(settingValue);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public T? GetSetting<T>(string key)
    {
        using var connection = OpenConnection();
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
        catch (JsonException)
        {
            // Un valor corrupto en la base de datos no debe impedir que la
            // aplicación arranque: se trata como si la preferencia no existiera.
            return default;
        }
    }

    /// <summary>Claves de ajustes que empiezan por un prefijo (para registrar voces locales).</summary>
    public IReadOnlyList<string> GetSettingKeys(string prefix)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Key FROM Settings WHERE Key LIKE $p ESCAPE '\\'";
        var escaped = prefix.Replace("\\", "\\\\", StringComparison.Ordinal)
                            .Replace("%", "\\%", StringComparison.Ordinal)
                            .Replace("_", "\\_", StringComparison.Ordinal);
        command.Parameters.AddWithValue("$p", escaped + "%");
        using var reader = command.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read())
            keys.Add(reader.GetString(0));
        return keys;
    }

    public void DeleteSetting(string key) => DeleteSettings(key);

    /// <summary>Elimina varias claves en una sola transacción.</summary>
    public void DeleteSettings(params string[] keys)
    {
        if (keys.Length == 0)
            return;

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM Settings WHERE Key=$k";
        var key = command.Parameters.Add("$k", Microsoft.Data.Sqlite.SqliteType.Text);

        foreach (var name in keys)
        {
            key.Value = name;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public void SaveDocument(string path, string title, int lastPosition = 0) =>
        Execute("""
            INSERT INTO Documents(Path, Title, LastPosition, AddedAt)
            VALUES($p, $t, $l, $d)
            ON CONFLICT(Path) DO UPDATE SET Title=$t, LastPosition=$l
            """,
            ("$p", path), ("$t", title), ("$l", lastPosition), ("$d", DateTimeOffset.UtcNow.ToString("O")));

    public IReadOnlyList<DocumentRecord> GetDocuments()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Path, Title, LastPosition, AddedAt FROM Documents ORDER BY AddedAt DESC";
        using var reader = command.ExecuteReader();
        var result = new List<DocumentRecord>();
        while (reader.Read())
            result.Add(new DocumentRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetInt32(3), reader.GetString(4)));
        return result;
    }

    public void SaveProfile(VoiceProfile profile) =>
        Execute("""
            INSERT INTO VoiceProfiles(Id, Name, VoiceId, EngineId, Rate, Volume, Pitch)
            VALUES($id, $n, $v, $e, $r, $vo, $p)
            ON CONFLICT(Id) DO UPDATE SET Name=$n, VoiceId=$v, EngineId=$e, Rate=$r, Volume=$vo, Pitch=$p
            """,
            ("$id", profile.Id), ("$n", profile.Name), ("$v", profile.VoiceId),
            ("$e", profile.EngineId), ("$r", profile.Rate), ("$vo", profile.Volume), ("$p", profile.Pitch));

    public IReadOnlyList<VoiceProfile> GetProfiles()
    {
        using var connection = OpenConnection();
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
                Debug.WriteLine("LocalStore.GetProfiles: fila con tipos inesperados descartada.");
                continue;
            }

            result.Add(new VoiceProfile(id, name, voiceId, engineId, rate, volume, pitch));
        }
        return result;
    }

    private static bool TryReadFiniteDouble(Microsoft.Data.Sqlite.SqliteDataReader reader, int ordinal, out double value)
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

    public void DeleteProfile(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        Execute("DELETE FROM VoiceProfiles WHERE Id=$id", ("$id", profileId));
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Libera las conexiones en pool de esta base de datos.</summary>
    public void Dispose()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
    }
}

public sealed record DocumentRecord(long Id, string Path, string Title, int LastPosition, string AddedAt);
