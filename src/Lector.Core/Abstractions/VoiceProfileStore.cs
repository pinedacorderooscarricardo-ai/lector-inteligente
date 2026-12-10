using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>
/// Gestión persistente de perfiles de voz. Separado de <see cref="IVoiceCatalog"/>
/// (descubrimiento y selección) para que cada consumidor dependa solo de lo que usa.
/// </summary>
public interface IVoiceProfileStore
{
    IReadOnlyList<VoiceProfile> GetProfiles();

    /// <summary>Perfil marcado como activo, o <c>null</c> si no hay ninguno válido.</summary>
    VoiceProfile? GetActiveProfile();

    void SaveProfile(VoiceProfile profile);

    /// <summary>Elimina el perfil; devuelve <c>false</c> si no existía.</summary>
    bool DeleteProfile(string profileId);

    /// <summary>Copia un perfil con un Id nuevo; <c>null</c> si el original no existe.</summary>
    VoiceProfile? DuplicateProfile(string profileId, string? newName = null);

    /// <summary>
    /// Aplica el perfil al motor real (voz y parámetros), lo marca como activo y
    /// persiste la voz por defecto. Lanza si el perfil es inválido o su voz ya no
    /// está disponible; en ese caso no se modifica nada persistido.
    /// </summary>
    Task ApplyProfileAsync(VoiceProfile profile, CancellationToken ct = default);
}
