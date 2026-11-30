using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Preferencias persistidas del lector. La escritura nunca bloquea la interfaz.</summary>
public interface IPreferencesStore
{
    T? Get<T>(string key);
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);
}

/// <summary>Catálogo de voces locales, con verificación real y registro de motores.</summary>
public interface IVoiceCatalog
{
    event EventHandler<SpeechError>? ErrorOccurred;
    string? DefaultVoiceId { get; }

    int RegisterEngines(IEnumerable<ISpeechEngine> engines);
    void EnsureHasEngines();
    Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default);
    Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default);
    void InvalidateVerification();
    void ClearDefaultVoice();
}

/// <summary>Importación de documentos desde la capa de aplicación.</summary>
public interface IDocumentImportService
{
    bool IsSupported(string path);
    Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default);
}
