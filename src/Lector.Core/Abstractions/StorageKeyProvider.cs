namespace Lector.Core.Abstractions;

/// <summary>
/// Entrega la clave con la que el almacén local cifra sus datos en reposo. Es un
/// puerto de la aplicación: cada host decide cómo protegerla (DPAPI del usuario
/// en Windows, Keystore del sistema en Android) sin que el almacén conozca la
/// plataforma, y la clave nunca se guarda en claro junto a la base.
/// </summary>
public interface IStorageKeyProvider
{
    /// <summary>AES-256: el tamaño que exige SQLCipher para una clave cruda.</summary>
    const int KeyLength = 32;

    /// <summary>
    /// Devuelve la clave existente o crea una nueva la primera vez. Puede lanzar
    /// si el almacén seguro de la plataforma no está disponible: en ese caso es
    /// preferible no arrancar a leer datos cifrados con una clave inventada.
    /// </summary>
    byte[] GetKey();
}
