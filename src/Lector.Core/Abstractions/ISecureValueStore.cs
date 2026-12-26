namespace Lector.Core.Abstractions;

/// <summary>
/// Acceso mínimo a un almacén seguro de cadenas de la plataforma (por ejemplo
/// <c>SecureStorage</c> en Android). La validación de la clave y la gestión de
/// sus fallos viven en el puerto de aplicación, no en la plataforma.
/// </summary>
public interface ISecureValueStore
{
    Task<string?> GetAsync(string key);

    Task SetAsync(string key, string value);
}
