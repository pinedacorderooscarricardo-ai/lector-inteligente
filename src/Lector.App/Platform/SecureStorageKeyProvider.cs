using System.Security.Cryptography;
using Lector.Core.Abstractions;
using Microsoft.Maui.Storage;

namespace Lector.App.Platform;

/// <summary>
/// Clave del almacén en <see cref="SecureStorage"/>: en Android la protege el
/// Keystore del sistema, de modo que una copia de la carpeta de datos no basta
/// para descifrar la base. La API es asíncrona; se ejecuta en un hilo del pool
/// para no bloquear el hilo de UI ni arriesgar un interbloqueo con su contexto.
/// </summary>
public sealed class SecureStorageKeyProvider : IStorageKeyProvider
{
    private const string KeyName = "lector_db_key";
    private readonly object _sync = new();
    private byte[]? _cached;

    public byte[] GetKey()
    {
        lock (_sync)
        {
            if (_cached is not null)
                return _cached;

            var stored = Task.Run(() => SecureStorage.Default.GetAsync(KeyName))
                .GetAwaiter().GetResult();
            if (stored is not null)
            {
                // Una clave guardada ilegible no se reemplaza: la base cifrada
                // con ella quedaría inaccesible sin que el usuario lo sepa.
                if (!TryDecode(stored, out var existing))
                    throw new InvalidDataException(
                        "La clave guardada en el almacén seguro no es válida.");
                return _cached = existing;
            }

            var created = RandomNumberGenerator.GetBytes(IStorageKeyProvider.KeyLength);
            Task.Run(() => SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(created)))
                .GetAwaiter().GetResult();
            return _cached = created;
        }
    }

    private static bool TryDecode(string? value, out byte[] key)
    {
        key = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            var decoded = Convert.FromBase64String(value);
            if (decoded.Length != IStorageKeyProvider.KeyLength)
                return false;
            key = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
