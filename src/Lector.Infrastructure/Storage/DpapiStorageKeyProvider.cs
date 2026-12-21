using System.Runtime.Versioning;
using System.Security.Cryptography;
using Lector.Core.Abstractions;

namespace Lector.Infrastructure.Storage;

/// <summary>
/// Clave del almacén protegida con DPAPI del usuario actual en un archivo aparte.
/// Sin la cuenta de Windows que la creó el archivo no se puede descifrar: una
/// copia robada de la carpeta de datos (o de la base) no revela el contenido.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiStorageKeyProvider : IStorageKeyProvider
{
    // Un archivo de clave vacío o a medio escribir solo puede observarse mientras
    // otro proceso lo crea: se reintenta su lectura un tiempo acotado.
    private static readonly TimeSpan ReadRetryWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly string _keyPath;
    private readonly object _sync = new();
    private byte[]? _cached;

    public DpapiStorageKeyProvider(string keyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPath);
        _keyPath = keyPath;
    }

    public byte[] GetKey()
    {
        lock (_sync)
        {
            if (_cached is not null)
                return _cached;

            if (File.Exists(_keyPath))
                return _cached = ReadProtectedKey();

            var created = RandomNumberGenerator.GetBytes(IStorageKeyProvider.KeyLength);
            var protectedKey = ProtectedData.Protect(created, optionalEntropy: null,
                DataProtectionScope.CurrentUser);

            var directory = Path.GetDirectoryName(_keyPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            try
            {
                // CreateNew: si dos procesos (app y consola) arrancan a la vez, solo
                // uno crea la clave y el otro lee la del ganador. Sobrescribirla
                // dejaría la base cifrada con una clave que ya no existe.
                using var stream = new FileStream(_keyPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None);
                stream.Write(protectedKey);
                stream.Flush(flushToDisk: true);
                return _cached = created;
            }
            catch (IOException) when (File.Exists(_keyPath))
            {
                return _cached = ReadProtectedKey();
            }
        }
    }

    private byte[] ReadProtectedKey()
    {
        var deadline = DateTime.UtcNow + ReadRetryWindow;
        while (true)
        {
            try
            {
                var protectedKey = File.ReadAllBytes(_keyPath);
                if (protectedKey.Length > 0)
                {
                    var key = ProtectedData.Unprotect(protectedKey, optionalEntropy: null,
                        DataProtectionScope.CurrentUser);
                    if (key.Length != IStorageKeyProvider.KeyLength)
                        throw new InvalidDataException(
                            $"La clave del almacén debe tener {IStorageKeyProvider.KeyLength} bytes; " +
                            $"el archivo tiene {key.Length}.");
                    return key;
                }
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                // Otro proceso la está escribiendo: se reintenta.
            }

            if (DateTime.UtcNow >= deadline)
                throw new InvalidDataException($"El archivo de clave '{_keyPath}' no contiene una clave legible.");
            Thread.Sleep(ReadRetryDelay);
        }
    }
}
