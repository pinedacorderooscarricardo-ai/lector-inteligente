using System.Data;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// La apertura centralizada de SQLite libera la conexión si falla la clave o los
/// PRAGMA, sin ocultar la excepción original ni dejar la conexión abierta.
/// </summary>
public class StorageConnectionFactoryTests
{
    [Fact]
    public void OpenConnection_WhenKeyConfigurationFails_DisposesConnectionAndRethrows()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"lector-factory-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var factory = new FailingApplyKeyFactory(Path.Combine(directory, "lector.db"));

            var error = Assert.Throws<InvalidOperationException>(() => factory.OpenConnection());

            Assert.Equal(FailingApplyKeyFactory.ErrorMessage, error.Message);
            Assert.NotNull(factory.CapturedConnection);
            Assert.Equal(ConnectionState.Closed, factory.CapturedConnection.State);
            Assert.Contains(ConnectionState.Closed, factory.StateChanges);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FailingApplyKeyFactory : StorageConnectionFactory
    {
        public const string ErrorMessage = "fallo simulado al aplicar la clave";

        public FailingApplyKeyFactory(string databasePath)
            : base(databasePath, new FixedKeyProvider())
        {
        }

        public SqliteConnection? CapturedConnection { get; private set; }

        public List<ConnectionState> StateChanges { get; } = new();

        internal override void ApplyKey(SqliteConnection connection)
        {
            CapturedConnection = connection;
            connection.StateChange += (_, args) => StateChanges.Add(args.CurrentState);
            throw new InvalidOperationException(ErrorMessage);
        }
    }

    private sealed class FixedKeyProvider : IStorageKeyProvider
    {
        public byte[] GetKey() => Enumerable.Repeat((byte)0x42, IStorageKeyProvider.KeyLength).ToArray();
    }
}
