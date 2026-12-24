namespace Lector.Core.Abstractions;

/// <summary>
/// Recuperación del almacén local cuando no se puede abrir con la clave actual
/// (por ejemplo, si se perdió el archivo de la clave y se generó otra). Permite
/// apartar la base sin borrarla y empezar de cero con un almacén nuevo.
/// </summary>
public interface IStorageRecovery
{
    /// <summary>
    /// Aparta la base y sus archivos asociados (WAL, diario, testigo de clave y
    /// copias de seguridad) a una carpeta junto a ella, sin borrarlos, para que
    /// el siguiente arranque cree un almacén nuevo. Devuelve la carpeta donde
    /// quedaron los archivos, o <see cref="string.Empty"/> si no había nada que
    /// apartar.
    /// </summary>
    string QuarantineUnreadableStore();
}
