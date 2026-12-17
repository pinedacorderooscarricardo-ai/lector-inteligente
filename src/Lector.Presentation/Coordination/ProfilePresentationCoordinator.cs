using Lector.Core.Abstractions;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.Coordination;

public enum ProfileApplyOutcome
{
    NotNeeded,
    Applied,
    RejectedWhilePlaying,
    Failed
}

public sealed record ProfileLoadResult(IReadOnlyList<VoiceProfile> Profiles, VoiceProfile? Selected);

/// <summary>Resultado de guardar: mensaje para la UI y perfil realmente persistido.</summary>
public sealed record ProfileSaveResult(string Status, VoiceProfile? Profile);

/// <summary>Resultado de duplicar/eliminar y si procede recargar la lista.</summary>
public sealed record ProfileMutationResult(string? Status, VoiceProfile? Profile, bool ReloadProfiles);

public sealed record ProfileApplyResult(ProfileApplyOutcome Outcome, string? Status,
    VoiceOption? MatchedVoice);

/// <summary>
/// CRUD y aplicación de perfiles de voz. Comparte con la selección manual la
/// compuerta que impide persistir voz/perfil en un orden distinto al aplicado.
/// </summary>
public sealed class ProfilePresentationCoordinator
{
    private readonly IVoiceProfileStore _profiles;
    private readonly SemaphoreSlim _selectionGate;

    // La compuerta es prestada por VoicePresentationCoordinator (dueña de la
    // selección manual): este coordinador la usa pero nunca la libera ni la dispone.
    public ProfilePresentationCoordinator(IVoiceProfileStore profiles, SemaphoreSlim selectionGate)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _selectionGate = selectionGate ?? throw new ArgumentNullException(nameof(selectionGate));
    }

    public ProfileLoadResult Load()
    {
        var profiles = _profiles.GetProfiles();
        var active = _profiles.GetActiveProfile();
        return new ProfileLoadResult(profiles, active ?? (profiles.Count > 0 ? profiles[0] : null));
    }

    public ProfileSaveResult Save(VoiceProfile? current, string? profileName, VoiceOption? voice,
        double rate, double volume, double pitch)
    {
        if (voice is null)
            return new ProfileSaveResult("Selecciona una voz antes de guardar el perfil.", null);

        var name = string.IsNullOrWhiteSpace(profileName)
            ? $"Perfil {voice.Label}"
            : profileName.Trim();
        var profile = new VoiceProfile(
            current?.Id ?? Guid.NewGuid().ToString("N"),
            name,
            voice.VoiceId,
            voice.Availability.EngineId,
            rate,
            volume,
            pitch);

        try
        {
            _profiles.SaveProfile(profile);
        }
        catch (Exception ex)
        {
            return new ProfileSaveResult(
                $"No se pudo guardar el perfil: {UserFacingErrors.Describe(ex)}", null);
        }

        return new ProfileSaveResult($"Perfil guardado: {profile.Name}", profile);
    }

    public ProfileMutationResult Duplicate(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return new ProfileMutationResult(null, null, false);

        VoiceProfile? copy;
        try
        {
            copy = _profiles.DuplicateProfile(profileId);
        }
        catch (Exception ex)
        {
            return new ProfileMutationResult(
                $"No se pudo duplicar el perfil: {UserFacingErrors.Describe(ex)}", null, false);
        }

        return new ProfileMutationResult(
            copy is null ? null : $"Perfil duplicado: {copy.Name}", copy, true);
    }

    public ProfileMutationResult Delete(string? profileId, string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return new ProfileMutationResult(null, null, false);

        bool deleted;
        try
        {
            deleted = _profiles.DeleteProfile(profileId);
        }
        catch (Exception ex)
        {
            return new ProfileMutationResult(
                $"No se pudo eliminar el perfil: {UserFacingErrors.Describe(ex)}", null, false);
        }

        return new ProfileMutationResult(
            deleted ? $"Perfil eliminado: {profileName}" : "El perfil ya no existía.", null, true);
    }

    /// <summary>
    /// Aplica el perfil al motor y, dentro de la misma compuerta, ejecuta la
    /// actualización visual para que el estado mostrado no se adelante al aplicado.
    /// </summary>
    public async Task<ProfileApplyResult> ApplyAsync(VoiceProfile profile,
        Func<bool> playbackActive, IReadOnlyList<VoiceOption> voices,
        Action<VoiceOption?, VoiceProfile>? applyToUi = null,
        Action<string>? reportStatus = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(playbackActive);
        ArgumentNullException.ThrowIfNull(voices);

        const string busy = "Detén la lectura para aplicar un perfil: la petición en curso conserva su voz y parámetros.";
        var gateTaken = false;
        try
        {
            await _selectionGate.WaitAsync(ct);
            gateTaken = true;

            if (playbackActive())
            {
                reportStatus?.Invoke(busy);
                return new ProfileApplyResult(ProfileApplyOutcome.RejectedWhilePlaying, busy, null);
            }

            try
            {
                await _profiles.ApplyProfileAsync(profile, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SpeechEngineBusyException)
            {
                // Carrera entre el estado de la UI y la reserva real del motor:
                // se informa igual que si la comprobación previa la hubiera visto.
                reportStatus?.Invoke(busy);
                return new ProfileApplyResult(ProfileApplyOutcome.RejectedWhilePlaying, busy, null);
            }
            catch (Exception ex)
            {
                var message = $"No se pudo aplicar el perfil: {UserFacingErrors.Describe(ex)}";
                reportStatus?.Invoke(message);
                return new ProfileApplyResult(ProfileApplyOutcome.Failed, message, null);
            }

            // La identidad es motor+voz, no solo el id de la voz. Si no está en
            // la lista (p. ej. filtrada por «solo locales»), la selección se
            // limpia: PlayAsync usará la voz persistida por el perfil.
            var match = voices.FirstOrDefault(v =>
                string.Equals(v.VoiceId, profile.VoiceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(v.Availability.EngineId, profile.EngineId, StringComparison.OrdinalIgnoreCase));

            applyToUi?.Invoke(match, profile);
            var applied = $"Perfil aplicado: {profile.Name}";
            reportStatus?.Invoke(applied);
            return new ProfileApplyResult(ProfileApplyOutcome.Applied, applied, match);
        }
        finally
        {
            if (gateTaken) _selectionGate.Release();
        }
    }
}
