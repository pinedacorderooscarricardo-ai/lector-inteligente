using Lector.Core.Abstractions;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del gestor de voces al catálogo usado por la UI y la CLI.</summary>
public sealed class VoiceCatalogAdapter : IVoiceCatalog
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
}
