using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Shared.Errors;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// Cifrado en reposo del almacén: la base y sus copias quedan ilegibles sin la
/// clave, una clave equivocada no destruye datos y las bases antiguas en claro
/// se migran conservando contenido y versión de esquema.
/// </summary>
public class EncryptedStoreTests
{
    private const string Secret = "texto-confidencial-del-usuario";

    [Fact]
    public void EncryptedStore_RoundTripsDataWithoutLeavingItInClear()
    {
        using var db = new TempDatabase();
        var key = Key(0x42);

        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
        {
            store.SetSetting("secreto", Secret);
            store.SaveProfile(new VoiceProfile("p1", Secret, "voz", "motor", 1, 1, 1));
            new ReadingHistoryAdapter(store).Add(
                new ReadingHistoryEntry("h1", Secret, @"C:\docs\secreto.txt", "txt", false, 1));
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // Ningún archivo del almacén (base, WAL, copias o testigo) deja el dato legible.
        foreach (var file in Directory.GetFiles(db.DirectoryPath))
            Assert.DoesNotContain(Secret, Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        Assert.False(StartsWithSqliteHeader(db.DatabasePath));

        using var reopened = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key));
        Assert.Equal(Secret, reopened.GetSetting<string>("secreto"));
        Assert.Equal(Secret, Assert.Single(reopened.GetProfiles()).Name);
        Assert.Equal(Secret, Assert.Single(reopened.GetReadingHistory()).Title);
    }

    [Fact]
    public void EncryptedStore_WithWrongKey_FailsClearlyAndKeepsTheFile()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(1))))
            store.SetSetting("clave", "valor");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var error = Assert.Throws<StorageKeyMismatchException>(() =>
            new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(2))));

        Assert.IsAssignableFrom<InvalidOperationException>(error);
        Assert.Contains("clave", error.Message, StringComparison.OrdinalIgnoreCase);
        // Nunca se aparta una base válida por una clave equivocada.
        Assert.True(File.Exists(db.DatabasePath));
        Assert.Empty(Directory.GetFiles(db.DirectoryPath, "*.corrupt-*"));
        Assert.Empty(Directory.GetDirectories(db.DirectoryPath, "*.keymismatch-*"));
    }

    [Fact]
    public void EncryptedStore_WithUnreadableKeyCheck_ReportsAccessErrorNotKeyMismatch()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var key = Key(14);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
            store.SetSetting("clave", "valor");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        using (new FileStream(db.DatabasePath + LocalStore.KeyCheckSuffix,
            FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<StorageKeyAccessException>(() =>
                new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)));

            Assert.Equal(StorageKeyFailureKind.TemporarilyUnavailable, error.Kind);
            Assert.IsAssignableFrom<IOException>(error.InnerException);
            Assert.False(error.IsRecoverable);
        }

        Assert.True(File.Exists(db.DatabasePath));
        Assert.True(File.Exists(db.DatabasePath + LocalStore.KeyCheckSuffix));
        Assert.Empty(Directory.GetDirectories(db.DirectoryPath, "*.keymismatch-*"));
        using var reopened = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key));
        Assert.Equal("valor", reopened.GetSetting<string>("clave"));
    }

    [Fact]
    public void PlaintextDatabase_IsEncryptedOnFirstOpenKeepingDataAndSchemaVersion()
    {
        using var db = new TempDatabase();
        using (var plain = new LocalStore(db.DatabasePath))
        {
            plain.SetSetting("clave", "valor");
            new ReadingHistoryAdapter(plain).Add(
                new ReadingHistoryEntry("h1", "Doc", @"C:\docs\a.txt", "txt", false, 1));
        }
        // Segunda apertura en claro: genera una copia de seguridad con el dato dentro.
        using (new LocalStore(db.DatabasePath)) { }
        Assert.NotEmpty(db.Backups());
        Assert.True(StartsWithSqliteHeader(db.DatabasePath));

        using var encrypted = new LocalStore(db.DatabasePath,
            keyProvider: new FixedKeyProvider(Key(3)));

        Assert.Equal("valor", encrypted.GetSetting<string>("clave"));
        Assert.Single(encrypted.GetReadingHistory());
        Assert.False(StartsWithSqliteHeader(db.DatabasePath));
        // Las copias en claro se borraron; la que se regenera al abrir ya está cifrada.
        foreach (var backup in db.Backups())
            Assert.False(StartsWithSqliteHeader(backup));
        Assert.True(File.Exists(db.DatabasePath + ".keycheck"));
        Assert.Equal(LocalStore.CurrentSchemaVersion, ReadUserVersion(db.DatabasePath, Key(3)));
    }

    [Fact]
    public void EncryptedBackupIsRestoredAfterCorruption()
    {
        using var db = new TempDatabase();
        var key = Key(4);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
            store.SetSetting("clave", "valor");
        // Segunda apertura: copia diaria (cifrada) con el dato dentro.
        using (new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key))) { }
        Assert.NotEmpty(db.Backups());

        // Archivo ilegible que no parece SQLite: con el testigo de clave, la clave
        // se da por buena y se recupera desde la copia como antes del cifrado.
        File.WriteAllBytes(db.DatabasePath, Enumerable.Repeat((byte)0x7F, 4096).ToArray());

        using var recovered = new LocalStore(db.DatabasePath,
            keyProvider: new FixedKeyProvider(key));
        Assert.Equal("valor", recovered.GetSetting<string>("clave"));
        Assert.NotEmpty(Directory.GetFiles(db.DirectoryPath, "*.corrupt-*"));
    }

    [Fact]
    public void KeyProviderWithInvalidLength_IsRejected()
    {
        using var db = new TempDatabase();
        Assert.Throws<ArgumentException>(() =>
            new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(new byte[16])));
    }

    [Fact]
    public void DpapiKeyProvider_PersistsTheKeyProtectedByTheUser()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        var first = new DpapiStorageKeyProvider(keyPath).GetKey();
        var second = new DpapiStorageKeyProvider(keyPath).GetKey();

        Assert.Equal(IStorageKeyProvider.KeyLength, first.Length);
        Assert.Equal(first, second);
        // El archivo guarda la clave cifrada por DPAPI, no la clave en claro.
        var stored = File.ReadAllBytes(keyPath);
        Assert.NotEqual(first, stored);
        Assert.DoesNotContain(Convert.ToHexString(first), Convert.ToHexString(stored));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void DpapiKeyProvider_CorruptBlob_ReportsMalformedKeyAndPreservesFile()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        var corrupt = Enumerable.Repeat((byte)0x5A, 64).ToArray();
        File.WriteAllBytes(keyPath, corrupt);

        var error = Assert.Throws<StorageKeyAccessException>(() =>
            new DpapiStorageKeyProvider(keyPath).GetKey());

        Assert.Equal(StorageKeyFailureKind.MalformedKey, error.Kind);
        Assert.True(error.IsRecoverable);
        Assert.IsAssignableFrom<CryptographicException>(error.InnerException);
        Assert.Equal(corrupt, File.ReadAllBytes(keyPath));
        Assert.DoesNotContain(db.DirectoryPath, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void DpapiKeyProvider_WrongProtectedLength_ReportsMalformedKeyAndPreservesFile()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        var protectedKey = ProtectedData.Protect(
            Enumerable.Repeat((byte)0x33, IStorageKeyProvider.KeyLength / 2).ToArray(),
            optionalEntropy: null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(keyPath, protectedKey);

        var error = Assert.Throws<StorageKeyAccessException>(() =>
            new DpapiStorageKeyProvider(keyPath).GetKey());

        Assert.Equal(StorageKeyFailureKind.MalformedKey, error.Kind);
        Assert.IsAssignableFrom<InvalidDataException>(error.InnerException);
        Assert.Equal(protectedKey, File.ReadAllBytes(keyPath));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void DpapiKeyProvider_EmptyFile_DoesNotReplaceItWithANewKey()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        File.WriteAllBytes(keyPath, Array.Empty<byte>());

        var error = Assert.Throws<StorageKeyAccessException>(() =>
            new DpapiStorageKeyProvider(keyPath, TimeSpan.Zero, TimeSpan.Zero).GetKey());

        Assert.Equal(StorageKeyFailureKind.MalformedKey, error.Kind);
        Assert.IsAssignableFrom<InvalidDataException>(error.InnerException);
        Assert.Empty(File.ReadAllBytes(keyPath));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void DpapiKeyProvider_LockedFile_ReportsTemporarilyUnavailable()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        _ = new DpapiStorageKeyProvider(keyPath).GetKey();
        var before = File.ReadAllBytes(keyPath);

        using var lockedFile = new FileStream(keyPath, FileMode.Open, FileAccess.ReadWrite,
            FileShare.None);
        StorageKeyAccessException? error;
        try
        {
            error = Assert.Throws<StorageKeyAccessException>(() =>
                new DpapiStorageKeyProvider(keyPath, TimeSpan.Zero, TimeSpan.Zero).GetKey());
        }
        finally
        {
            lockedFile.Dispose();
        }

        Assert.Equal(StorageKeyFailureKind.TemporarilyUnavailable, error.Kind);
        Assert.IsAssignableFrom<IOException>(error.InnerException);
        Assert.Equal(before, File.ReadAllBytes(keyPath));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void DpapiKeyProvider_UnwritableKeyPath_ReportsAccessDenied()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var keyPath = Path.Combine(db.DirectoryPath, "lector.key");
        Directory.CreateDirectory(keyPath);

        var error = Assert.Throws<StorageKeyAccessException>(() =>
            new DpapiStorageKeyProvider(keyPath, TimeSpan.Zero, TimeSpan.Zero).GetKey());

        Assert.Equal(StorageKeyFailureKind.AccessDenied, error.Kind);
        Assert.IsAssignableFrom<UnauthorizedAccessException>(error.InnerException);
        Assert.True(Directory.Exists(keyPath));
    }

    [Theory]
    [InlineData(StorageKeyFailureKind.MalformedKey)]
    [InlineData(StorageKeyFailureKind.AccessDenied)]
    [InlineData(StorageKeyFailureKind.TemporarilyUnavailable)]
    [InlineData(StorageKeyFailureKind.ProviderUnavailable)]
    public void KeyProviderFailure_IsTypedAndDoesNotCreateOrTouchStoreFiles(StorageKeyFailureKind kind)
    {
        using var db = new TempDatabase();
        var inner = new IOException("detalle interno");
        var provider = new ThrowingKeyProvider(() =>
            new StorageKeyAccessException(kind, "mensaje estable", inner));

        var error = Assert.Throws<StorageKeyAccessException>(() =>
            new LocalStore(db.DatabasePath, keyProvider: provider));

        Assert.Equal(kind, error.Kind);
        Assert.Equal("mensaje estable", error.Message);
        Assert.Equal(inner, error.InnerException);
        Assert.Empty(Directory.GetFileSystemEntries(db.DirectoryPath));
    }

    [Fact]
    public void KeyProviderAbsent_CreatesKeyOnlyThroughProviderAndOpensStore()
    {
        using var db = new TempDatabase();
        var provider = new CreatingKeyProvider();

        using var store = new LocalStore(db.DatabasePath, keyProvider: provider);

        Assert.Equal(1, provider.Calls);
        Assert.Equal(IStorageKeyProvider.KeyLength, provider.Key.Length);
        Assert.True(File.Exists(db.DatabasePath + ".keycheck"));
    }

    [Fact]
    public void Quarantine_MovesDatabaseKeyCheckAndBackupsWithoutDeletingThem()
    {
        using var db = new TempDatabase();
        var oldKey = Key(5);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(oldKey)))
            store.SetSetting("clave", "valor");
        // Segunda apertura: copia diaria cifrada con el dato dentro.
        using (new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(oldKey))) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.WriteAllText(db.DatabasePath + "-wal", "wal");
        File.WriteAllText(db.DatabasePath + "-shm", "shm");

        var folder = new LocalStoreRecovery(db.DatabasePath).QuarantineUnreadableStore();

        Assert.StartsWith("lector.db.keymismatch-", Path.GetFileName(folder), StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(db.DirectoryPath), Path.GetDirectoryName(folder));
        Assert.True(File.Exists(Path.Combine(folder, "lector.db")));
        Assert.True(File.Exists(Path.Combine(folder, "lector.db.keycheck")));
        Assert.True(File.Exists(Path.Combine(folder, "lector.db-wal")));
        Assert.True(File.Exists(Path.Combine(folder, "lector.db-shm")));
        Assert.NotEmpty(Directory.GetFiles(folder, "lector.db.bak-*"));
        // Nada quedó en la ubicación original: el siguiente arranque crea un almacén nuevo.
        Assert.False(File.Exists(db.DatabasePath));
        Assert.False(File.Exists(db.DatabasePath + ".keycheck"));
        Assert.Empty(db.Backups());
        Assert.Empty(Directory.GetFiles(db.DirectoryPath, "*.db-wal"));
        Assert.Empty(Directory.GetFiles(db.DirectoryPath, "*.db-shm"));

        // Empezar de cero con la clave nueva funciona y no ve los datos antiguos.
        using var fresh = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(6)));
        Assert.Null(fresh.GetSetting<string>("clave"));

        // Los datos apartados siguen intactos y se pueden abrir con la clave antigua.
        using var preserved = new LocalStore(Path.Combine(folder, "lector.db"),
            keyProvider: new FixedKeyProvider(oldKey));
        Assert.Equal("valor", preserved.GetSetting<string>("clave"));
    }

    [Fact]
    public void Quarantine_WithoutStoreFiles_ReturnsEmpty()
    {
        using var db = new TempDatabase();

        var folder = new LocalStoreRecovery(db.DatabasePath).QuarantineUnreadableStore();

        Assert.Equal(string.Empty, folder);
        Assert.Empty(Directory.GetFileSystemEntries(db.DirectoryPath));
    }

    [Fact]
    public void Quarantine_WhenAFileCannotBeMoved_KeepsTheStoreInPlace()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var db = new TempDatabase();
        var key = Key(7);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
            store.SetSetting("clave", "valor");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // Un proceso con el archivo abierto sin compartir borrado impide renombrarlo.
        using (new FileStream(db.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() =>
                new LocalStoreRecovery(db.DatabasePath).QuarantineUnreadableStore());
        }

        Assert.True(File.Exists(db.DatabasePath));
        Assert.True(File.Exists(db.DatabasePath + ".keycheck"));
        Assert.Empty(Directory.GetDirectories(db.DirectoryPath, "*.keymismatch-*"));
        // El almacén original sigue siendo utilizable con su clave.
        using var reopened = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key));
        Assert.Equal("valor", reopened.GetSetting<string>("clave"));
    }

    [Fact]
    public void EncryptedStore_WithoutKeyCheckAndWrongKey_ReportsKeyMismatchAndKeepsFiles()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(8))))
            store.SetSetting("clave", "valor");
        using (new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(8)))) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        // Se perdió el testigo de clave (o se copió la base sin él).
        File.Delete(db.DatabasePath + ".keycheck");
        var backupsBefore = db.Backups();
        Assert.NotEmpty(backupsBefore);

        var error = Assert.Throws<StorageKeyMismatchException>(() =>
            new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(9))));

        Assert.NotNull(error.InnerException);
        Assert.True(File.Exists(db.DatabasePath));
        Assert.Equal(backupsBefore.Length, db.Backups().Length);
        Assert.Empty(Directory.GetDirectories(db.DirectoryPath, "*.keymismatch-*"));
        Assert.Empty(Directory.GetFiles(db.DirectoryPath, "*.corrupt-*"));
    }

    [Fact]
    public void EncryptedStore_WithoutKeyCheckAndCorruptDatabase_RestoresValidBackupAndRewritesKeyCheck()
    {
        using var db = new TempDatabase();
        var key = Key(10);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
            store.SetSetting("clave", "valor");
        using (new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key))) { }
        Assert.NotEmpty(db.Backups());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(db.DatabasePath + ".keycheck");
        File.WriteAllBytes(db.DatabasePath, Enumerable.Repeat((byte)0x7F, 4096).ToArray());

        using var recovered = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key));

        Assert.Equal("valor", recovered.GetSetting<string>("clave"));
        Assert.True(File.Exists(db.DatabasePath + ".keycheck"));
        Assert.NotEmpty(Directory.GetFiles(db.DirectoryPath, "*.corrupt-*"));
    }

    [Fact]
    public void NativeEngine_IsAtLeastTheVersionThatFixesCve2025_6965()
    {
        using var db = new TempDatabase();
        var key = Key(11);
        using (new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key))) { }

        var version = ReadScalar(db.DatabasePath, key, "SELECT sqlite_version();");

        Assert.True(Version.Parse(version) >= new Version(3, 50, 2),
            $"El motor nativo embebido es SQLite {version}, anterior a 3.50.2 (CVE-2025-6965).");
    }

    [Fact]
    public void EncryptedStore_UsesSqlCipherFourFormat()
    {
        using var db = new TempDatabase();
        var key = Key(12);
        using (var store = new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(key)))
            store.SetSetting("clave", "valor");

        // El formato debe seguir siendo SQLCipher 4: si el proveedor cambia de
        // esquema por defecto, las bases existentes dejarían de abrirse y la
        // versión anterior de la aplicación no podría leer las nuevas.
        Assert.Equal("sqlcipher", ReadScalar(db.DatabasePath, key, "SELECT sqlite3mc_config('cipher');"));
        Assert.Equal("4", ReadScalar(db.DatabasePath, key, "PRAGMA legacy;"));
    }

    // --- Utilidades de prueba -------------------------------------------------

    private static byte[] Key(byte seed) =>
        Enumerable.Repeat(seed, IStorageKeyProvider.KeyLength).ToArray();

    private static bool StartsWithSqliteHeader(string path)
    {
        // El almacén puede seguir abierto: se comparte la lectura como hace él.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> header = stackalloc byte[16];
        return stream.Read(header) == header.Length &&
               header.SequenceEqual("SQLite format 3\0"u8);
    }

    private static int ReadUserVersion(string path, byte[] key) =>
        Convert.ToInt32(ReadScalar(path, key, "PRAGMA user_version;"), System.Globalization.CultureInfo.InvariantCulture);

    private static string ReadScalar(string path, byte[] key, string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using (var keyCommand = connection.CreateCommand())
        {
            keyCommand.CommandText =
                $"PRAGMA cipher = 'sqlcipher{{legacy=4}}'; PRAGMA key = \"x'{Convert.ToHexString(key)}'\";";
            keyCommand.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private sealed class FixedKeyProvider : IStorageKeyProvider
    {
        private readonly byte[] _key;
        public FixedKeyProvider(byte[] key) => _key = key;
        public byte[] GetKey() => _key;
    }

    private sealed class ThrowingKeyProvider : IStorageKeyProvider
    {
        private readonly Func<Exception> _error;
        public ThrowingKeyProvider(Func<Exception> error) => _error = error;
        public byte[] GetKey() => throw _error();
    }

    private sealed class CreatingKeyProvider : IStorageKeyProvider
    {
        public byte[] Key { get; } = Key(13);
        public int Calls { get; private set; }
        public byte[] GetKey()
        {
            Calls++;
            return Key;
        }
    }

    private sealed class TempDatabase : IDisposable
    {
        public TempDatabase()
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), $"lector-cifrado-{Guid.NewGuid():N}");
            Directory.CreateDirectory(DirectoryPath);
            DatabasePath = Path.Combine(DirectoryPath, "lector.db");
        }

        public string DirectoryPath { get; }
        public string DatabasePath { get; }

        public string[] Backups() => Directory.GetFiles(DirectoryPath, "lector.db.bak-*");

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
