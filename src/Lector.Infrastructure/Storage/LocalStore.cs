using System.Globalization;
using System.Text.Json;
using Lector.Core.Abstractions;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Storage;

/// <summary>Almacenamiento local SQLite para ajustes y perfiles de voz.</summary>
public sealed class LocalStore : IDisposable
{
    // Espera máxima cuando otra conexión mantiene el bloqueo de escritura.
    // 5 s se agotaban con 8 escritores concurrentes en discos lentos (las pruebas
    // de concurrencia fallaban con 'database is locked'); 30 s es el valor por
    // defecto de Microsoft.Data.Sqlite y deja margen sin bloquear indefinidamente.
    private const int BusyTimeoutMilliseconds = 30_000;
    /// <summary>Versión del esquema que escribe esta aplicación.</summary>
    public const int CurrentSchemaVersion = 3;
    // Copias de seguridad: como mucho una al día y solo se conservan las tres últimas.
    public const int MaxBackups = 3;
    private static readonly TimeSpan BackupInterval = TimeSpan.FromHours(24);
    private readonly string _connectionString;
    private readonly string _databasePath;
    private readonly IDiagnosticsSink _diagnostics;
    private int _disposed;

    public LocalStore(string databasePath, IDiagnosticsSink? diagnostics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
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
        catch (Exception ex) when (IsCorruption(ex))
        {
            // Una base corrupta (archivo truncado, escritura interrumpida) no
            // debe impedir arrancar: se pone en cuarentena —no se borra— y se
            // intenta restaurar la copia de seguridad válida más reciente. Si no
            // se puede apartar (p. ej. bloqueada por otro proceso), el error
            // original se propaga tal cual.
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"{ex.Message} Se intentará recuperar la base de datos.", ex);
            if (!TryQuarantineCorruptDatabase())
                throw;
            if (!TryRestoreNewestValidBackup())
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    "No hay copias de seguridad válidas que restaurar: se creará una base vacía.");
            }
            Initialize();
        }
    }

    /// <summary>
    /// Solo la corrupción real justifica apartar la base: un bloqueo o una ruta
    /// inaccesible se propaga sin mover archivos del usuario.
    /// </summary>
    private static bool IsCorruption(Exception ex) =>
        ex is DatabaseCorruptionException ||
        ex is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 11 or 26 };

    private bool TryQuarantineCorruptDatabase()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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

    /// <summary>
    /// Abre una conexión con el timeout de bloqueo configurado. Cada operación usa su
    /// propia conexión (el pool de SQLite las reutiliza); centralizar la apertura evita
    /// que una ruta nueva olvide los PRAGMA de convivencia entre lectores y escritores.
    /// </summary>
    private Microsoft.Data.Sqlite.SqliteConnection OpenConnection()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        // Borrar filas (historial, preferencias) deja de conservar su contenido en
        // páginas libres: las escrituras de esta conexión las sobrescriben a ceros.
        command.CommandText = $"PRAGMA secure_delete=ON; PRAGMA busy_timeout={BusyTimeoutMilliseconds};";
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

        // SQLite no lanza al leer una base dañada: hay que preguntarle.
        VerifyIntegrity(connection);

        var version = ReadSchemaVersion(connection);
        if (version > CurrentSchemaVersion)
        {
            // Nunca se degrada una base creada por una versión más nueva: podría
            // perder columnas o datos que esta versión no conoce. Se avisa y se usa.
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"El esquema almacenado (v{version}) es más nuevo que el admitido (v{CurrentSchemaVersion}): no se migra.");
            return;
        }

        if (version > 0 && version < CurrentSchemaVersion)
        {
            // El estado anterior a una migración siempre queda en una copia.
            CreateBackup(connection,
                $"previa a la migración v{version}→v{CurrentSchemaVersion}");
        }

        ApplyMigrations(connection, version);

        // Una base recién creada no aporta nada como copia; a partir de la
        // segunda apertura sí se protege lo escrito en la sesión anterior.
        if (version > 0)
            CreateBackupIfDue(connection);
    }

    private static void VerifyIntegrity(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        var result = command.ExecuteScalar() as string;
        if (!string.Equals(result, "ok", StringComparison.Ordinal))
            throw new DatabaseCorruptionException(
                $"La verificación de integridad de SQLite falló: {result ?? "sin resultado"}.");
    }

    private static int ReadSchemaVersion(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Aplica un paso por versión, cada uno en su propia transacción junto con el
    /// aumento de <c>user_version</c>: si un paso falla, esquema y versión revierten
    /// juntos y la copia previa queda intacta.
    /// </summary>
    private void ApplyMigrations(Microsoft.Data.Sqlite.SqliteConnection connection, int fromVersion)
    {
        for (var target = fromVersion + 1; target <= CurrentSchemaVersion; target++)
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
    private static void Migrate(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, int targetVersion)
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

    private IReadOnlyList<string> EnumerateBackups()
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

    private void CreateBackupIfDue(Microsoft.Data.Sqlite.SqliteConnection connection)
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
    private void CreateBackup(Microsoft.Data.Sqlite.SqliteConnection connection, string reason)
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
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException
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
            .Skip(MaxBackups))
        {
            try
            {
                File.Delete(old);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private bool TryRestoreNewestValidBackup()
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

    private static bool IsValidDatabase(string path)
    {
        try
        {
            var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
            }.ToString();
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            return string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException
            or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Corrupción detectada por quick_check (SQLite no lanza por sí solo).</summary>
    private sealed class DatabaseCorruptionException : Exception
    {
        public DatabaseCorruptionException(string message) : base(message) { }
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
        // BEGIN IMMEDIATE: toma el bloqueo de escritura al inicio, con
        // busy_timeout esperando. Un BEGIN diferido que primero lee y luego
        // quiere escribir falla con "database is locked" sin esperar.
        using var transaction = connection.BeginTransaction(deferred: false);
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

    public void DeleteSetting(string key) => DeleteSettings(key);

    /// <summary>Elimina varias claves en una sola transacción.</summary>
    public void DeleteSettings(params string[] keys)
    {
        if (keys.Length == 0)
            return;

        using var connection = OpenConnection();
        // IMMEDIATE: el bloqueo se adquiere al empezar y busy_timeout puede esperar.
        using var transaction = connection.BeginTransaction(deferred: false);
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

    /// <summary>Tope de entradas conservadas: las más antiguas se descartan al añadir.</summary>
    public const int MaxReadingHistoryEntries = 50;

    public void AddReadingHistory(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.SourcePath);

        using var connection = OpenConnection();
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
            trim.Parameters.AddWithValue("$max", MaxReadingHistoryEntries);
            trim.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<ReadingHistoryEntry> GetReadingHistory(int limit = MaxReadingHistoryEntries)
    {
        using var connection = OpenConnection();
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

    public bool DeleteReadingHistory(string entryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ReadingHistory WHERE Id = $id";
        command.Parameters.AddWithValue("$id", entryId);
        var deleted = command.ExecuteNonQuery() > 0;
        if (deleted)
            DeleteBackups();
        return deleted;
    }

    public void ClearReadingHistory()
    {
        Execute("DELETE FROM ReadingHistory");
        DeleteBackups();
    }

    /// <summary>
    /// Borra las copias de seguridad: conservan el historial que el usuario acaba
    /// de eliminar y se regeneran en la próxima apertura. Un fallo al borrar una
    /// copia no deshace el borrado pedido: solo se registra.
    /// </summary>
    private void DeleteBackups()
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

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Libera las conexiones en pool de esta base de datos. Es idempotente y, a
    /// partir de aquí, cualquier operación falla con <see cref="ObjectDisposedException"/>
    /// en lugar de reabrir la base por accidente.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(_connectionString);
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
    }
}

