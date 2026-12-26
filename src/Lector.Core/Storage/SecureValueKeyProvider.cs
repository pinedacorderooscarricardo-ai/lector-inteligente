using System.Security.Cryptography;
using Lector.Core.Abstractions;
using Lector.Shared.Errors;

namespace Lector.Core.Storage;

/// <summary>
/// Clave del almacén guardada como Base64 en un almacén seguro de cadenas de la
/// plataforma. Una clave existente ilegible no se reemplaza nunca: se informa
/// como clave malformada y se conserva el valor guardado. Los permisos, la
/// indisponibilidad temporal y los fallos del proveedor se distinguen entre sí.
/// </summary>
public sealed class SecureValueKeyProvider : IStorageKeyProvider
{
    public const string DefaultKeyName = "lector_db_key";

    private readonly ISecureValueStore _store;
    private readonly string _keyName;
    private readonly object _sync = new();
    private byte[]? _cached;

    public SecureValueKeyProvider(ISecureValueStore store, string keyName = DefaultKeyName)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        _keyName = keyName;
    }

    public byte[] GetKey()
    {
        lock (_sync)
        {
            if (_cached is not null)
                return _cached;

            var stored = Invoke(() => _store.GetAsync(_keyName));
            if (stored is not null)
            {
                // Una clave guardada ilegible no se reemplaza: la base cifrada
                // con ella quedaría inaccesible sin que el usuario lo sepa.
                if (!StorageKeyEncoding.TryDecode(stored, out var existing))
                {
                    throw StorageKeyAccessException.MalformedKey(
                        new InvalidDataException("La clave guardada en el almacén seguro no es válida."));
                }
                return _cached = existing;
            }

            var created = RandomNumberGenerator.GetBytes(IStorageKeyProvider.KeyLength);
            Invoke(() => _store.SetAsync(_keyName, Convert.ToBase64String(created)));
            return _cached = created;
        }
    }

    private static T Invoke<T>(Func<Task<T>> operation)
    {
        try
        {
            // La API del almacén seguro suele ser asíncrona y puede usar el
            // contexto de la actividad; se ejecuta en un hilo del pool para no
            // bloquear la UI ni arriesgar un interbloqueo con ese contexto.
            return Task.Run(operation).GetAwaiter().GetResult();
        }
        catch (UnauthorizedAccessException ex)
        {
            throw StorageKeyAccessException.AccessDenied(ex);
        }
        catch (IOException ex)
        {
            throw StorageKeyAccessException.TemporarilyUnavailable(ex);
        }
        catch (OperationCanceledException ex)
        {
            throw StorageKeyAccessException.TemporarilyUnavailable(ex);
        }
        catch (Exception ex) when (ex is not StorageKeyAccessException)
        {
            // Un fallo del Keystore o de la plataforma no demuestra que la clave
            // guardada esté dañada: se informa como proveedor no disponible.
            throw StorageKeyAccessException.ProviderUnavailable(ex);
        }
    }

    private static void Invoke(Func<Task> operation) =>
        Invoke(async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        });
}
