using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// Persistencia real sobre SQLite en disco: migraciones versionadas, copias con
/// rotación, recuperación tras corrupción, concurrencia y ciclo de vida.
/// </summary>
public class PersistenceIntegrityTests
{
    [Fact]
    public void LegacyV1DatabaseIsMigratedWithoutLosingData()
    {
        using var db = new TempDatabase();
        CreateLegacyDatabase(db.DatabasePath, 1, withHistoryTable: false, ("Velocidad", "1.5"));

        using var store = new LocalStore(db.DatabasePath);

        // Los datos anteriores siguen ahí y el esquema quedó al día.
        Assert.Equal(1.5, store.GetSetting<double>("Velocidad"));
        Assert.Equal(LocalStore.CurrentSchemaVersion, ReadUserVersion(db.DatabasePath));
        // Copia previa a la migración: si hubiera un fallo, el estado original existe.
        Assert.Single(db.Backups());

        // La tabla añadida por la migración es usable.
        var history = new ReadingHistoryAdapter(store);
        history.Add(new ReadingHistoryEntry("h1", "Doc", @"C:\docs\a.txt", "txt", false, 1));
        Assert.Single(history.GetRecent());
    }

    [Fact]
    public void BackupsRotateToTheNewestEntries()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath))
            store.SetSetting("clave", 1);

        // Copias antiguas simuladas: la siguiente apertura crea una nueva y rota.
        for (var i = 0; i < LocalStore.MaxBackups; i++)
        {
            var old = $"{db.DatabasePath}.bak-202001010000000{i}0";
            File.WriteAllText(old, "copia antigua");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-10 - i));
        }

        using (new LocalStore(db.DatabasePath))
        {
        }

        var backups = db.Backups().OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
        Assert.Equal(LocalStore.MaxBackups, backups.Length);
        // La más reciente es la creada ahora mismo, no una simulada.
        Assert.Contains(DateTime.UtcNow.ToString("yyyyMMdd"), Path.GetFileName(backups[0]));
    }

    [Fact]
    public void DeletingHistoryAlsoDeletesBackupsThatCouldRetainIt()
    {
        using var db = new TempDatabase();
        using (var first = new LocalStore(db.DatabasePath))
        {
            var history = new ReadingHistoryAdapter(first);
            history.Add(new ReadingHistoryEntry("h1", "Doc", @"C:\docs\a.txt", "txt", false, 1));
        }

        // Segunda apertura: la copia diaria protege lo escrito en la anterior.
        using (new LocalStore(db.DatabasePath)) { }
        Assert.NotEmpty(db.Backups());

        using var store = new LocalStore(db.DatabasePath);
        Assert.True(store.DeleteReadingHistory("h1"));
        Assert.Empty(db.Backups());

        // Se regenera al reabrir y el borrado total del historial también la quita.
        using (new LocalStore(db.DatabasePath)) { }
        Assert.NotEmpty(db.Backups());
        store.ClearReadingHistory();
        Assert.Empty(db.Backups());
    }

    [Fact]
    public void CorruptDatabaseIsRestoredFromTheNewestValidBackup()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath))
            store.SetSetting("clave", "valor");
        // Segunda apertura: crea la copia diaria (ya con el dato dentro).
        using (new LocalStore(db.DatabasePath))
        {
        }
        Assert.NotEmpty(db.Backups());

        File.WriteAllText(db.DatabasePath, "esto no es una base de datos SQLite");

        var sink = new RecordingSink();
        using var recovered = new LocalStore(db.DatabasePath, sink);

        Assert.Equal("valor", recovered.GetSetting<string>("clave"));
        // El archivo dañado nunca se borra: queda en cuarentena por si se rescata algo.
        Assert.Single(Directory.GetFiles(db.DirectoryPath, "lector.db.corrupt-*"));
        Assert.Contains(sink.Entries, e =>
            e.Level == DiagnosticLevel.Information && e.Message.Contains("restaurada"));
    }

    [Fact]
    public void InvalidNewestBackupFallsBackToAnOlderValidOne()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath))
            store.SetSetting("clave", "valor");
        using (new LocalStore(db.DatabasePath))
        {
        }

        // Una copia más reciente pero ilegible no debe impedir la recuperación.
        var fake = $"{db.DatabasePath}.bak-{DateTime.UtcNow.AddMinutes(5):yyyyMMddHHmmssfff}";
        File.WriteAllText(fake, "no es sqlite");
        File.SetLastWriteTimeUtc(fake, DateTime.UtcNow.AddMinutes(5));

        File.WriteAllText(db.DatabasePath, "esto no es una base de datos SQLite");

        var sink = new RecordingSink();
        using var recovered = new LocalStore(db.DatabasePath, sink);

        Assert.Equal("valor", recovered.GetSetting<string>("clave"));
        Assert.Contains(sink.Entries, e =>
            e.Level == DiagnosticLevel.Warning && e.Message.Contains("no supera"));
    }

    [Fact]
    public void CorruptSettingIsLoggedWithoutItsValue()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath))
        {
            store.SetSetting("secreta", "texto confidencial");
            ExecuteRaw(db.DatabasePath,
                "UPDATE Settings SET Value='{no-es-json' WHERE Key='secreta';");
        }

        var sink = new RecordingSink();
        using var reopened = new LocalStore(db.DatabasePath, sink);

        Assert.Null(reopened.GetSetting<string>("secreta"));
        Assert.Contains(sink.Entries, e =>
            e.Level == DiagnosticLevel.Warning && e.Message.Contains("secreta"));
        // Nunca se registra el valor: podría contener texto del usuario.
        Assert.DoesNotContain(sink.Entries, e => e.Message.Contains("confidencial"));
    }

    [Fact]
    public void FutureSchemaVersionIsNotDowngraded()
    {
        using var db = new TempDatabase();
        using (var store = new LocalStore(db.DatabasePath))
            store.SetSetting("clave", 7);

        SetUserVersion(db.DatabasePath, 99);

        using var reopened = new LocalStore(db.DatabasePath);

        Assert.Equal(7, reopened.GetSetting<int>("clave"));
        Assert.Equal(99, ReadUserVersion(db.DatabasePath));
    }

    [Fact]
    public void FailedMigrationRollsBackVersionAndKeepsTheBackup()
    {
        using var db = new TempDatabase();
        CreateLegacyDatabase(db.DatabasePath, 2, withHistoryTable: false, ("clave", "valor"));
        // Esquema ajeno: la migración v3 (índice sobre AddedAtUtc) fallará.
        ExecuteRaw(db.DatabasePath, "CREATE TABLE ReadingHistory (Id TEXT PRIMARY KEY);");

        Assert.ThrowsAny<Exception>(() => new LocalStore(db.DatabasePath));

        // Ni la versión ni los datos cambian, y el estado previo está respaldado.
        Assert.Equal(2, ReadUserVersion(db.DatabasePath));
        Assert.Single(db.Backups());
        Assert.Equal("valor", ReadRawSetting(db.DatabasePath, "clave"));
    }

    [Fact]
    public void DisposeIsIdempotentAndRejectsLaterUse()
    {
        using var db = new TempDatabase();
        var store = new LocalStore(db.DatabasePath);

        store.Dispose();
        store.Dispose();

        Assert.Throws<ObjectDisposedException>(() => store.GetSetting<int>("clave"));
        Assert.Throws<ObjectDisposedException>(() => store.SetSetting("clave", 1));
    }

    [Fact]
    public void TwoInstancesWritingConcurrentlyDoNotLoseWrites()
    {
        using var db = new TempDatabase();
        using var first = new LocalStore(db.DatabasePath);
        using var second = new LocalStore(db.DatabasePath);
        var stores = new[] { first, second };

        Parallel.For(0, 8, worker =>
        {
            var store = stores[worker % stores.Length];
            for (var i = 0; i < 10; i++)
                store.SetSetting($"clave-{worker}", i);
        });

        for (var worker = 0; worker < 8; worker++)
            Assert.Equal(9, first.GetSetting<int>($"clave-{worker}"));
    }

    // --- Utilidades de prueba -------------------------------------------------

    private sealed class TempDatabase : IDisposable
    {
        public TempDatabase()
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}");
            Directory.CreateDirectory(DirectoryPath);
            DatabasePath = Path.Combine(DirectoryPath, "lector.db");
        }

        public string DirectoryPath { get; }
        public string DatabasePath { get; }

        public string[] Backups() =>
            Directory.GetFiles(DirectoryPath, "lector.db.bak-*");

        public void Dispose()
        {
            // El pool de SQLite mantiene archivos abiertos hasta liberarlo.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class RecordingSink : IDiagnosticsSink
    {
        public List<(DiagnosticLevel Level, string Category, string Message)> Entries { get; } = new();

        public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
        {
            lock (Entries) Entries.Add((level, category, message));
        }
    }

    private static void CreateLegacyDatabase(string path, int version, bool withHistoryTable,
        params (string Key, string Value)[] settings)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
            CREATE TABLE VoiceProfiles (
                Id TEXT PRIMARY KEY, Name TEXT NOT NULL, VoiceId TEXT NOT NULL,
                EngineId TEXT NOT NULL, Rate REAL NOT NULL, Volume REAL NOT NULL, Pitch REAL NOT NULL);
            """;
        if (withHistoryTable)
            command.CommandText += """
                CREATE TABLE ReadingHistory (
                    Id TEXT PRIMARY KEY, Title TEXT NOT NULL, SourcePath TEXT NOT NULL,
                    Format TEXT NOT NULL, IsCode INTEGER NOT NULL, AddedAtUtc INTEGER NOT NULL);
                """;
        command.ExecuteNonQuery();

        foreach (var (key, value) in settings)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO Settings(Key, Value) VALUES($k, $v);";
            insert.Parameters.AddWithValue("$k", key);
            insert.Parameters.AddWithValue("$v", value);
            insert.ExecuteNonQuery();
        }

        using var stamp = connection.CreateCommand();
        stamp.CommandText = $"PRAGMA user_version={version};";
        stamp.ExecuteNonQuery();
    }

    private static void ExecuteRaw(string path, string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void SetUserVersion(string path, int version) =>
        ExecuteRaw(path, $"PRAGMA user_version={version};");

    private static int ReadUserVersion(string path)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static string? ReadRawSetting(string path, string key)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key=$k;";
        command.Parameters.AddWithValue("$k", key);
        return command.ExecuteScalar() as string;
    }
}
