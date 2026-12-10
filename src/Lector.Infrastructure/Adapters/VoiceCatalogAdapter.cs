using Lector.Core.Abstractions;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del gestor de voces al catálogo usado por la UI y la CLI.</summary>
public sealed class VoiceCatalogAdapter : IVoiceCatalog, IVoiceProfileStore
{
    private readonly VoiceManager _manager;

    public VoiceCatalogAdapter(VoiceManager manager) =>
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));

    public event EventHandler<SpeechError>? ErrorOccurred
    {
        add => _manager.ErrorOccurred += value;
        remove => _manager.ErrorOccurred -= value;
    }

    public string? DefaultVoiceId => _manager.DefaultVoiceId;

    public string? DefaultEngineId => _manager.DefaultEngineId;

    public int RegisterEngines(IEnumerable<ISpeechEngine> engines) => _manager.RegisterEngines(engines);

    public void EnsureHasEngines() => _manager.EnsureHasEngines();

    public Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default) =>
        _manager.GetVoicesAsync(ct);

    // El contrato sitúa 'persist' antes de ct; el método concreto lo añade al final.
    public Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default) =>
        _manager.SelectAvailableAsync(voice, requireVerified, ct, persist);

    public void InvalidateVerification() => _manager.InvalidateVerification();

    public void ClearDefaultVoice() => _manager.ClearDefaultVoice();

    // IVoiceProfileStore: perfiles persistentes sobre el mismo gestor.
    public IReadOnlyList<VoiceProfile> GetProfiles() => _manager.GetProfiles();

    public VoiceProfile? GetActiveProfile() => _manager.GetActiveProfile();

    public void SaveProfile(VoiceProfile profile) => _manager.SaveProfile(profile);

    public bool DeleteProfile(string profileId) => _manager.DeleteProfile(profileId);

    public VoiceProfile? DuplicateProfile(string profileId, string? newName = null) =>
        _manager.DuplicateProfile(profileId, newName);

    public Task ApplyProfileAsync(VoiceProfile profile, CancellationToken ct = default) =>
        _manager.ApplyProfileAsync(profile, ct);
}
