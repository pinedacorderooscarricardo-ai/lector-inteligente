using System.Text;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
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

        var error = Assert.Throws<InvalidDataException>(() =>
            new LocalStore(db.DatabasePath, keyProvider: new FixedKeyProvider(Key(2))));

        Assert.Contains("clave", error.Message, StringComparison.OrdinalIgnoreCase);
        // Nunca se aparta una base válida por una clave equivocada.
        Assert.True(File.Exists(db.DatabasePath));
        Assert.Empty(Directory.GetFiles(db.DirectoryPath, "*.corrupt-*"));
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

    private static int ReadUserVersion(string path, byte[] key)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using (var keyCommand = connection.CreateCommand())
        {
            keyCommand.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(key)}'\";";
            keyCommand.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private sealed class FixedKeyProvider : IStorageKeyProvider
    {
        private readonly byte[] _key;
        public FixedKeyProvider(byte[] key) => _key = key;
        public byte[] GetKey() => _key;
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
