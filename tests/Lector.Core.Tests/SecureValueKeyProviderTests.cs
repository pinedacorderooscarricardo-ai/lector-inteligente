using Lector.Core.Abstractions;
using Lector.Core.Storage;
using Lector.Shared.Errors;
using Xunit;

namespace Lector.Core.Tests;

public class SecureValueKeyProviderTests
{
    [Fact]
    public void ExistingValidKey_IsDecodedAndNeverOverwritten()
    {
        var key = Enumerable.Repeat((byte)0x2A, IStorageKeyProvider.KeyLength).ToArray();
        var store = new FakeSecureValueStore
        {
            Stored = Convert.ToBase64String(key)
        };
        var provider = new SecureValueKeyProvider(store);

        var actual = provider.GetKey();

        Assert.Equal(key, actual);
        Assert.Equal(1, store.GetCalls);
        Assert.Equal(0, store.SetCalls);
        Assert.Equal(Convert.ToBase64String(key), store.Stored);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-es-base64")]
    [InlineData("QUJD")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==")]
    public void MalformedStoredKey_IsReportedAndNeverOverwritten(string stored)
    {
        var store = new FakeSecureValueStore { Stored = stored };
        var provider = new SecureValueKeyProvider(store);

        var error = Assert.Throws<StorageKeyAccessException>(() => provider.GetKey());

        Assert.Equal(StorageKeyFailureKind.MalformedKey, error.Kind);
        Assert.True(error.IsRecoverable);
        Assert.IsAssignableFrom<InvalidDataException>(error.InnerException);
        Assert.Equal(0, store.SetCalls);
        Assert.Equal(stored, store.Stored);
        Assert.DoesNotContain("no-es-base64", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingKey_CreatesA32ByteKeyAndCachesIt()
    {
        var store = new FakeSecureValueStore();
        var provider = new SecureValueKeyProvider(store);

        var first = provider.GetKey();
        var second = provider.GetKey();

        Assert.Equal(IStorageKeyProvider.KeyLength, first.Length);
        Assert.Equal(first, second);
        Assert.Equal(1, store.GetCalls);
        Assert.Equal(1, store.SetCalls);
        var decoded = Convert.FromBase64String(Assert.IsType<string>(store.Stored));
        Assert.Equal(first, decoded);

        var reopened = new SecureValueKeyProvider(store).GetKey();
        Assert.Equal(first, reopened);
        Assert.Equal(1, store.SetCalls);
    }

    [Fact]
    public async Task AccessDenied_IsTypedAndPreservesOriginalException()
    {
        var inner = new UnauthorizedAccessException(@"acceso denegado a C:\datos\privados");
        var store = new FakeSecureValueStore { GetError = inner };

        var error = await Task.Run(() => Assert.Throws<StorageKeyAccessException>(
            () => new SecureValueKeyProvider(store).GetKey()));

        Assert.Equal(StorageKeyFailureKind.AccessDenied, error.Kind);
        Assert.Same(inner, error.InnerException);
        Assert.False(error.IsRecoverable);
        Assert.Equal(0, store.SetCalls);
    }

    [Fact]
    public async Task TemporaryFailure_IsTypedAndDoesNotCreateKey()
    {
        var inner = new IOException("disco ocupado");
        var store = new FakeSecureValueStore { GetError = inner };

        var error = await Task.Run(() => Assert.Throws<StorageKeyAccessException>(
            () => new SecureValueKeyProvider(store).GetKey()));

        Assert.Equal(StorageKeyFailureKind.TemporarilyUnavailable, error.Kind);
        Assert.Same(inner, error.InnerException);
        Assert.False(error.IsRecoverable);
        Assert.Equal(0, store.SetCalls);
    }

    [Fact]
    public async Task ProviderFailure_IsTypedAndPreservesOriginalException()
    {
        var inner = new InvalidOperationException("Keystore no disponible");
        var store = new FakeSecureValueStore { GetError = inner };

        var error = await Task.Run(() => Assert.Throws<StorageKeyAccessException>(
            () => new SecureValueKeyProvider(store).GetKey()));

        Assert.Equal(StorageKeyFailureKind.ProviderUnavailable, error.Kind);
        Assert.Same(inner, error.InnerException);
        Assert.False(error.IsRecoverable);
        Assert.Equal(0, store.SetCalls);
    }

    [Fact]
    public async Task FailureWhileSavingNewKey_IsTypedAndNotCached()
    {
        var inner = new IOException("sin espacio");
        var store = new FakeSecureValueStore { SetError = inner };
        var provider = new SecureValueKeyProvider(store);

        var error = await Task.Run(() => Assert.Throws<StorageKeyAccessException>(provider.GetKey));

        Assert.Equal(StorageKeyFailureKind.TemporarilyUnavailable, error.Kind);
        Assert.Same(inner, error.InnerException);
        Assert.Equal(1, store.SetCalls);

        store.SetError = null;
        Assert.Equal(IStorageKeyProvider.KeyLength, provider.GetKey().Length);
        Assert.Equal(2, store.SetCalls);
    }

    private sealed class FakeSecureValueStore : ISecureValueStore
    {
        public string? Stored { get; set; }
        public Exception? GetError { get; set; }
        public Exception? SetError { get; set; }
        public int GetCalls { get; private set; }
        public int SetCalls { get; private set; }

        public Task<string?> GetAsync(string key)
        {
            GetCalls++;
            return GetError is null
                ? Task.FromResult(Stored)
                : Task.FromException<string?>(GetError);
        }

        public Task SetAsync(string key, string value)
        {
            SetCalls++;
            if (SetError is not null)
                return Task.FromException(SetError);
            Stored = value;
            return Task.CompletedTask;
        }
    }
}
