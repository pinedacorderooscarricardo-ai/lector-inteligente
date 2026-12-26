using System.Runtime.Versioning;
using System.Security.Cryptography;
using Lector.Core.Abstractions;
using Lector.Shared.Errors;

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

    private readonly TimeSpan _readRetryWindow;
    private readonly TimeSpan _readRetryDelay;
    private readonly string _keyPath;
    private readonly object _sync = new();
    private byte[]? _cached;

    public DpapiStorageKeyProvider(string keyPath)
        : this(keyPath, ReadRetryWindow, ReadRetryDelay)
    {
    }

    internal DpapiStorageKeyProvider(string keyPath, TimeSpan readRetryWindow, TimeSpan readRetryDelay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPath);
        if (readRetryWindow < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(readRetryWindow));
        if (readRetryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(readRetryDelay));
        _keyPath = keyPath;
        _readRetryWindow = readRetryWindow;
        _readRetryDelay = readRetryDelay;
    }

    public byte[] GetKey()
    {
        lock (_sync)
        {
            if (_cached is not null)
                return _cached;

            try
            {
                if (File.Exists(_keyPath))
                    return _cached = ReadProtectedKey();

                var created = RandomNumberGenerator.GetBytes(IStorageKeyProvider.KeyLength);
                byte[] protectedKey;
                try
                {
                    protectedKey = ProtectedData.Protect(created, optionalEntropy: null,
                        DataProtectionScope.CurrentUser);
                }
                catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
                {
                    throw StorageKeyAccessException.ProviderUnavailable(ex);
                }

                var directory = Path.GetDirectoryName(_keyPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                FileStream stream;
                try
                {
                    // CreateNew: si dos procesos (app y consola) arrancan a la vez, solo
                    // uno crea la clave y el otro lee la del ganador. Sobrescribirla
                    // dejaría la base cifrada con una clave que ya no existe.
                    stream = new FileStream(_keyPath, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(_keyPath))
                {
                    return _cached = ReadProtectedKey();
                }

                using (stream)
                {
                    stream.Write(protectedKey);
                    stream.Flush(flushToDisk: true);
                }
                return _cached = created;
            }
            catch (StorageKeyAccessException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                throw StorageKeyAccessException.AccessDenied(ex);
            }
            catch (IOException ex)
            {
                throw StorageKeyAccessException.TemporarilyUnavailable(ex);
            }
            catch (PlatformNotSupportedException ex)
            {
                throw StorageKeyAccessException.ProviderUnavailable(ex);
            }
        }
    }

    private byte[] ReadProtectedKey()
    {
        var deadline = DateTime.UtcNow + _readRetryWindow;
        while (true)
        {
            try
            {
                var protectedKey = File.ReadAllBytes(_keyPath);
                if (protectedKey.Length > 0)
                {
                    byte[] key;
                    try
                    {
                        // Solo un blob que DPAPI no puede descifrar se clasifica como
                        // clave dañada; los fallos de E/S o permisos no llegan aquí.
                        key = ProtectedData.Unprotect(protectedKey, optionalEntropy: null,
                            DataProtectionScope.CurrentUser);
                    }
                    catch (CryptographicException ex)
                    {
                        throw StorageKeyAccessException.MalformedKey(ex);
                    }

                    if (key.Length != IStorageKeyProvider.KeyLength)
                    {
                        throw StorageKeyAccessException.MalformedKey(
                            new InvalidDataException(
                                $"La clave del almacén debe tener {IStorageKeyProvider.KeyLength} bytes; " +
                                $"el archivo tiene {key.Length}."));
                    }
                    return key;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw StorageKeyAccessException.AccessDenied(ex);
            }
            catch (IOException ex)
            {
                if (DateTime.UtcNow >= deadline)
                    throw StorageKeyAccessException.TemporarilyUnavailable(ex);
            }

            if (DateTime.UtcNow >= deadline)
                throw StorageKeyAccessException.MalformedKey(
                    new InvalidDataException("El archivo de clave está vacío o incompleto."));
            Thread.Sleep(_readRetryDelay);
        }
    }
}
