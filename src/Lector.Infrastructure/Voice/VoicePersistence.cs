using Lector.Infrastructure.Storage;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Persistencia de voz por defecto, perfil activo y perfiles guardados. Todo lo que
/// modifica la voz y el perfil activo comparte la misma compuerta para que nunca
/// quede una selección parcial o imposible de resolver al arrancar.
/// </summary>
internal sealed class VoicePersistence
{
    private readonly LocalStore _store;
    private readonly object _stateGate = new();
    private string? _defaultVoiceId;
    private string? _defaultEngineId;

    public VoicePersistence(LocalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _defaultVoiceId = store.GetSetting<string>("DefaultVoiceId");
        _defaultEngineId = store.GetSetting<string>("DefaultEngineId");
    }

    public string? DefaultVoiceId
    {
        get { lock (_stateGate) return _defaultVoiceId; }
    }

    /// <summary>Motor de la voz persistida (la identidad de una voz es motor+voz).</summary>
    public string? DefaultEngineId
    {
        get { lock (_stateGate) return _defaultEngineId; }
    }

    public void PersistSelection(string voiceId, string engineId)
    {
        lock (_stateGate)
        {
            // Voz y motor se guardan juntos: una escritura parcial dejaría una
            // selección imposible de resolver al siguiente arranque. Elegir la
            // voz a mano desactiva el perfil activo (ya no describe la voz real).
            _store.SetSettings(
                ("DefaultVoiceId", voiceId),
                ("DefaultEngineId", engineId),
                ("ActiveProfileId", string.Empty));
            _defaultVoiceId = voiceId;
            _defaultEngineId = engineId;
        }
    }

    /// <summary>Limpia la preferencia persistida cuando la voz desaparece del dispositivo.</summary>
    public void ClearDefaults()
    {
        lock (_stateGate)
        {
            // Una sola transacción: voz, motor y perfil activo dejan de existir juntos.
            _store.DeleteSettings("DefaultVoiceId", "DefaultEngineId", "ActiveProfileId");
            _defaultVoiceId = null;
            _defaultEngineId = null;
        }
    }

    /// <summary>Perfil activo y voz por defecto forman una sola unidad lógica.</summary>
    public void PersistAppliedProfile(VoiceProfile profile)
    {
        lock (_stateGate)
        {
            _store.SetSettings(
                ("ActiveProfileId", profile.Id),
                ("DefaultVoiceId", profile.VoiceId),
                ("DefaultEngineId", profile.EngineId));
            _defaultVoiceId = profile.VoiceId;
            _defaultEngineId = profile.EngineId;
        }
    }

    /// <summary>Valida y guarda el perfil. No comprueba que la voz exista: eso ocurre al aplicarlo.</summary>
    public void SaveProfile(VoiceProfile profile)
    {
        ValidateProfile(profile);
        _store.SaveProfile(profile);
    }

    public IReadOnlyList<VoiceProfile> GetProfiles() => _store.GetProfiles();

    /// <summary>Perfil activo persistido, aplicable desde la interfaz.</summary>
    public VoiceProfile? GetActiveProfile()
    {
        var id = _store.GetSetting<string>("ActiveProfileId");
        return string.IsNullOrWhiteSpace(id) ? null : GetProfiles().FirstOrDefault(p => p.Id == id);
    }

    public bool DeleteProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return false;
        if (GetProfiles().All(p => !string.Equals(p.Id, profileId, StringComparison.Ordinal)))
            return false;

        lock (_stateGate)
        {
            _store.DeleteProfile(profileId);
            // Si era el activo, deja de apuntarlo: la voz por defecto sigue siendo
            // la última aplicada y el resto de perfiles no se ve afectado.
            if (string.Equals(_store.GetSetting<string>("ActiveProfileId"), profileId,
                    StringComparison.Ordinal))
                _store.DeleteSetting("ActiveProfileId");
        }
        return true;
    }

    public VoiceProfile? DuplicateProfile(string profileId, string? newName = null)
    {
        var original = GetProfiles().FirstOrDefault(p =>
            string.Equals(p.Id, profileId, StringComparison.Ordinal));
        if (original is null)
            return null;

        var copy = original with
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(newName) ? $"{original.Name} (copia)" : newName.Trim()
        };
        // Ruta validada: un perfil cargado inválido no puede re-persistirse tal cual.
        SaveProfile(copy);
        return copy;
    }

    /// <summary>
    /// Un perfil inválido nunca llega al almacén ni al motor: Id, nombre, voz y motor
    /// son obligatorios y los parámetros deben estar en el rango que los motores admiten.
    /// </summary>
    public static void ValidateProfile(VoiceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Id))
            throw new ArgumentException("El perfil necesita un identificador.", nameof(profile));
        if (string.IsNullOrWhiteSpace(profile.Name))
            throw new ArgumentException("El perfil necesita un nombre.", nameof(profile));
        if (string.IsNullOrWhiteSpace(profile.VoiceId))
            throw new ArgumentException("El perfil necesita una voz.", nameof(profile));
        if (string.IsNullOrWhiteSpace(profile.EngineId))
            throw new ArgumentException("El perfil necesita un motor de voz.", nameof(profile));
        // Forma negada: NaN supera en falso ambas comparaciones directas.
        if (!(profile.Rate >= 0.1 && profile.Rate <= 5.0))
            throw new ArgumentException("La velocidad del perfil debe estar entre 0.1 y 5.0.", nameof(profile));
        if (!(profile.Volume >= 0.0 && profile.Volume <= 1.0))
            throw new ArgumentException("El volumen del perfil debe estar entre 0.0 y 1.0.", nameof(profile));
        if (!(profile.Pitch >= 0.0 && profile.Pitch <= 2.0))
            throw new ArgumentException("El tono del perfil debe estar entre 0.0 y 2.0.", nameof(profile));
    }
}
