using Lector.Core.Abstractions;
using Lector.Core.Storage;
using Microsoft.Maui.Storage;

namespace Lector.App.Platform;

/// <summary>
/// Clave del almacén en <see cref="SecureStorage"/>: en Android la protege el
/// Keystore del sistema, de modo que una copia de la carpeta de datos no basta
/// para descifrar la base. La validación y los errores tipados viven en
/// <see cref="SecureValueKeyProvider"/>, que se prueba sin MAUI.
/// </summary>
public sealed class SecureStorageKeyProvider : IStorageKeyProvider
{
    private readonly SecureValueKeyProvider _inner;

    public SecureStorageKeyProvider()
        : this(new MauiSecureValueStore())
    {
    }

    internal SecureStorageKeyProvider(ISecureValueStore store) =>
        _inner = new SecureValueKeyProvider(store);

    public byte[] GetKey() => _inner.GetKey();

    private sealed class MauiSecureValueStore : ISecureValueStore
    {
        public Task<string?> GetAsync(string key) => SecureStorage.Default.GetAsync(key);

        public Task SetAsync(string key, string value) =>
            SecureStorage.Default.SetAsync(key, value);
    }
}
