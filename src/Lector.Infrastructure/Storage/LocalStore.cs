using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Lector.Infrastructure.Storage.Repositories;
using Lector.Infrastructure.Storage.Security;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Storage;

/// <summary>
/// Almacenamiento local SQLite para ajustes, perfiles de voz e historial. Esta
/// fachada conserva el contrato público y delega en piezas internas: conexión y
/// clave (<c>Database/</c>), esquema y copias (<c>Database/</c>), cifrado y
/// testigo de clave (<c>Security/</c>) y repositorios (<c>Repositories/</c>).
/// </summary>
public sealed class LocalStore : IDisposable
{
    // Espera máxima cuando otra conexión mantiene el bloqueo de escritura.
    // 5 s se agotaban con 8 escritores concurrentes en discos lentos (las pruebas
    // de concurrencia fallaban con 'database is locked'); 30 s es el valor por
    // defecto de Microsoft.Data.Sqlite y deja margen sin bloquear indefinidamente.
    internal const int BusyTimeoutMilliseconds = 30_000;
    /// <summary>Versión del esquema que escribe esta aplicación.</summary>
    public const int CurrentSchemaVersion = 3;
    // Copias de seguridad: como mucho una al día y solo se conservan las tres últimas.
    public const int MaxBackups = 3;
    internal const string KeyCheckSuffix = ".keycheck";
    /// <summary>Tope de entradas conservadas: las más antiguas se descartan al añadir.</summary>
    public const int MaxReadingHistoryEntries = 50;

    private readonly StorageConnectionFactory _database;
    private readonly StorageKeyCheck _keyCheck;
    private readonly BackupManager _backups;
    private readonly SettingsRepository _settings;
    private readonly VoiceProfileRepository _profiles;
    private readonly ReadingHistoryRepository _history;
    private readonly IDiagnosticsSink _diagnostics;

    /// <summary>
    /// Almacén local. Con <paramref name="keyProvider"/> la base (y sus copias) se
    /// cifran con SQLCipher; sin él queda en claro, como en las bases antiguas y
    /// en las pruebas que no ejercitan el cifrado.
    /// </summary>
    public LocalStore(string databasePath, IDiagnosticsSink? diagnostics = null,
        IStorageKeyProvider? keyProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
        _database = new StorageConnectionFactory(databasePath, keyProvider);
        _keyCheck = new StorageKeyCheck(_database.Key, databasePath + KeyCheckSuffix, _diagnostics);
        _backups = new BackupManager(databasePath, _database, _diagnostics);
        _settings = new SettingsRepository(_database, _diagnostics);
        _profiles = new VoiceProfileRepository(_database, _diagnostics);
        _history = new ReadingHistoryRepository(_database, _diagnostics);

        // Una clave equivocada no se trata como corrupción: se falla con un
        // mensaje claro antes de abrir, sin apartar jamás el archivo del usuario.
        // El host captura esta excepción y ofrece apartar la base y empezar de cero.
        if (_database.Key is not null && _keyCheck.Exists && !_keyCheck.Matches())
            throw new StorageKeyMismatchException();

        try
        {
            // Bases anteriores al cifrado: se convierten conservando los datos.
            if (_database.Key is not null && File.Exists(databasePath) &&
                StorageFiles.IsPlaintextDatabase(databasePath))
            {
                StoreEncryption.EncryptExistingDatabase(_database, _backups, _diagnostics);
            }

            Initialize();
            if (_database.Key is not null)
                _keyCheck.WriteIfMissing();
        }
        catch (Exception ex) when (SchemaMigrator.IsCorruption(ex) && CanQuarantine())
        {
            // Una base corrupta (archivo truncado, escritura interrumpida) no
            // debe impedir arrancar: se pone en cuarentena —no se borra— y se
            // intenta restaurar la copia de seguridad válida más reciente. Si no
            // se puede apartar (p. ej. bloqueada por otro proceso), el error
            // original se propaga tal cual.
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"{ex.Message} Se intentará recuperar la base de datos.", ex);
            if (!_backups.TryQuarantineCorruptDatabase())
                throw;
            if (!_backups.TryRestoreNewestValidBackup())
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                    "No hay copias de seguridad válidas que restaurar: se creará una base vacía.");
            }

            // Una copia anterior al cifrado se restaura en claro: se cifra antes
            // de abrirla con la clave, o SQLCipher no podría leerla.
            if (_database.Key is not null && File.Exists(databasePath) &&
                StorageFiles.IsPlaintextDatabase(databasePath))
            {
                StoreEncryption.EncryptExistingDatabase(_database, _backups, _diagnostics);
            }
            Initialize();
            if (_database.Key is not null)
                _keyCheck.WriteIfMissing();
        }
        catch (Exception ex) when (SchemaMigrator.IsCorruption(ex) && _database.Key is not null &&
            !_keyCheck.Exists && !StorageFiles.IsPlaintextDatabase(databasePath))
        {
            // Sin testigo de clave y sin copia válida que confirme la clave, una
            // base cifrada que no se abre puede deberse a una clave equivocada
            // (p. ej. se copió la base sin su testigo) o a daño sin respaldo.
            // Se informa como clave no válida para que la app ofrezca apartar la
            // base y empezar de cero, conservando los archivos.
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                "La base cifrada no se pudo abrir con la clave actual y no hay testigo que la valide.", ex);
            throw new StorageKeyMismatchException(ex);
        }
    }

    /// <summary>
    /// Solo la corrupción real justifica apartar la base; sin testigo de clave, la
    /// clave solo se da por buena si alguna copia de seguridad se abre con ella.
    /// </summary>
    private bool CanQuarantine()
    {
        if (_keyCheck.Exists)
            return _keyCheck.Matches();
        if (_database.Key is null || StorageFiles.IsPlaintextDatabase(_database.DatabasePath))
            return true;
        return _backups.EnumerateBackups().Any(_backups.IsValidDatabase);
    }

    private void Initialize()
    {
        using var connection = _database.OpenConnection();
        // WAL permite leer mientras se escribe y reduce los bloqueos entre las
        // conexiones cortas que usa la aplicación. Es persistente en el archivo.
        using (var journal = connection.CreateCommand())
        {
            journal.CommandText = "PRAGMA journal_mode=WAL;";
            journal.ExecuteNonQuery();
        }

        // SQLite no lanza al leer una base dañada: hay que preguntarle.
        SchemaMigrator.VerifyIntegrity(connection);

        var version = SchemaMigrator.ReadVersion(connection);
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
            _backups.CreateBackup(connection,
                $"previa a la migración v{version}→v{CurrentSchemaVersion}");
        }

        SchemaMigrator.Apply(connection, version);

        // Una base recién creada no aporta nada como copia; a partir de la
        // segunda apertura sí se protege lo escrito en la sesión anterior.
        if (version > 0)
            _backups.CreateBackupIfDue(connection);
    }

    // value admite null porque IPreferencesStore.SetAsync<T> no restringe T:
    // JsonSerializer.Serialize(null) persiste "null" y GetSetting<T> lo lee como default.
    public void SetSetting(string key, object? value) => _settings.SetSettings((key, value));

    /// <summary>
    /// Escribe varias claves en una sola transacción: o se aplican todas o ninguna.
    /// Evita que un fallo a mitad deje, por ejemplo, DefaultVoiceId sin su motor.
    /// </summary>
    public void SetSettings(params (string Key, object? Value)[] values) =>
        _settings.SetSettings(values);

    public T? GetSetting<T>(string key) => _settings.GetSetting<T>(key);

    public void DeleteSetting(string key) => _settings.DeleteSettings(key);

    /// <summary>Elimina varias claves en una sola transacción.</summary>
    public void DeleteSettings(params string[] keys) => _settings.DeleteSettings(keys);

    public void SaveProfile(VoiceProfile profile) => _profiles.Save(profile);

    public IReadOnlyList<VoiceProfile> GetProfiles() => _profiles.GetAll();

    public void DeleteProfile(string profileId) => _profiles.Delete(profileId);

    public void AddReadingHistory(ReadingHistoryEntry entry) => _history.Add(entry);

    public IReadOnlyList<ReadingHistoryEntry> GetReadingHistory(int limit = MaxReadingHistoryEntries) =>
        _history.Get(limit);

    public bool DeleteReadingHistory(string entryId)
    {
        var deleted = _history.Delete(entryId);
        if (deleted)
            _backups.DeleteBackups();
        return deleted;
    }

    public void ClearReadingHistory()
    {
        _history.Clear();
        _backups.DeleteBackups();
    }

    /// <summary>
    /// Libera las conexiones en pool de esta base de datos. Es idempotente y, a
    /// partir de aquí, cualquier operación falla con <see cref="ObjectDisposedException"/>
    /// en lugar de reabrir la base por accidente.
    /// </summary>
    public void Dispose() => _database.Dispose();
}
