using Lector.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace Lector.Infrastructure.Storage.Database;

/// <summary>
/// Dueño de la cadena de conexión, la clave y el pool de SQLite del almacén.
/// Centraliza la apertura para que ninguna ruta olvide aplicar la clave ni los
/// PRAGMA de convivencia entre lectores y escritores.
/// </summary>
internal class StorageConnectionFactory : IDisposable
{
    private readonly string _connectionString;
    private readonly byte[]? _key;
    private int _disposed;

    internal StorageConnectionFactory(string databasePath, IStorageKeyProvider? keyProvider)
    {
        DatabasePath = databasePath;
        _key = keyProvider?.GetKey();
        if (_key is { Length: not IStorageKeyProvider.KeyLength })
            throw new ArgumentException(
                $"La clave del almacén debe tener {IStorageKeyProvider.KeyLength} bytes.",
                nameof(keyProvider));

        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // El constructor escapa ';' y otros caracteres especiales de la ruta:
        // una interpolación directa permitiría alterar las propiedades de conexión.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            // Espera acotada cuando otra conexión mantiene el bloqueo de escritura,
            // en lugar de fallar de inmediato con "database is locked".
            DefaultTimeout = LocalStore.BusyTimeoutMilliseconds / 1000
        }.ToString();
    }

    internal string DatabasePath { get; }

    internal string ConnectionString => _connectionString;

    internal byte[]? Key => _key;

    internal SqliteConnection OpenConnection()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();

            // La clave debe aplicarse antes de cualquier otra sentencia, como exige
            // SQLCipher. Se usa la forma de clave cruda (x'…'): la clave ya son 32
            // bytes aleatorios, así que el KDF de SQLCipher solo añadiría latencia a
            // cada apertura de conexión.
            if (_key is not null)
                ApplyKey(connection);

            using var command = connection.CreateCommand();
            // Borrar filas (historial, preferencias) deja de conservar su contenido en
            // páginas libres: las escrituras de esta conexión las sobrescriben a ceros.
            command.CommandText = $"PRAGMA secure_delete=ON; PRAGMA busy_timeout={LocalStore.BusyTimeoutMilliseconds};";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            // Si la apertura, la clave o los PRAGMA fallan, la conexión no debe
            // quedar abierta ni retenida en el pool: se libera y se propaga el
            // error original.
            connection.Dispose();
            throw;
        }
    }

    internal virtual void ApplyKey(SqliteConnection connection)
    {
        using var key = connection.CreateCommand();
        // El formato se fija explícitamente a SQLCipher 4, el de las bases ya
        // existentes: misma cabecera y misma clave cruda de 32 bytes, de modo que
        // una base antigua se abre sin migración y una nueva sigue siendo legible
        // por la versión anterior de la aplicación.
        key.CommandText =
            $"PRAGMA cipher = 'sqlcipher{{legacy=4}}'; PRAGMA key = \"x'{Convert.ToHexString(_key!)}'\";";
        key.ExecuteNonQuery();
    }

    /// <summary>
    /// Libera las conexiones en pool de esta base de datos. Es idempotente y, a
    /// partir de aquí, cualquier apertura falla con <see cref="ObjectDisposedException"/>
    /// en lugar de reabrir la base por accidente.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }
}
