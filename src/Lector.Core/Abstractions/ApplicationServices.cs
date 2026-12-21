using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Preferencias persistidas del lector. La escritura nunca bloquea la interfaz.</summary>
public interface IPreferencesStore
{
    T? Get<T>(string key);

    /// <summary>
    /// Encola una escritura. Las escrituras de una misma instancia se aplican en el
    /// orden en que se solicitaron; la tarea devuelta solo termina cuando la escritura
    /// concreta se ha completado (o ha fallado).
    /// </summary>
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);

    /// <summary>
    /// Espera a que se hayan aplicado todas las escrituras encoladas. Se usa al
    /// suspender o cerrar la aplicación para no perder la última preferencia.
    /// </summary>
    Task FlushAsync(CancellationToken ct = default);

    /// <summary>
    /// Espera máxima recomendada para un volcado síncrono al suspender o cerrar
    /// (cuando el host no puede esperar de forma asíncrona). Debe cubrir el
    /// bloqueo de escritura del almacén con margen: un plazo menor perdería la
    /// última preferencia justo cuando otra conexión retiene el bloqueo.
    /// </summary>
    TimeSpan FlushTimeout => TimeSpan.FromSeconds(35);
}

/// <summary>Catálogo de voces locales, con verificación real y registro de motores.</summary>
public interface IVoiceCatalog
{
    event EventHandler<SpeechError>? ErrorOccurred;
    string? DefaultVoiceId { get; }

    /// <summary>
    /// Motor de la voz persistida. La identidad de una voz es el par
    /// (motor, voz): dos proveedores pueden exponer el mismo identificador.
    /// Miembro por defecto para no romper implementaciones existentes.
    /// </summary>
    string? DefaultEngineId => null;

    int RegisterEngines(IEnumerable<ISpeechEngine> engines);
    void EnsureHasEngines();
    Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default);
    Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default);
    void InvalidateVerification();
    void ClearDefaultVoice();
}

/// <summary>
/// Historial de documentos importados (recientes). Registrar un documento ya
/// presente (misma ruta) lo mueve al frente en vez de duplicarlo.
/// </summary>
public interface IReadingHistoryStore
{
    /// <summary>Entradas más recientes primero, como máximo <paramref name="limit"/>.</summary>
    IReadOnlyList<ReadingHistoryEntry> GetRecent(int limit = 50);

    /// <summary>Añade (o refresca por ruta) una entrada y descarta las más antiguas al pasar el tope.</summary>
    void Add(ReadingHistoryEntry entry);

    /// <summary>Elimina una entrada por Id; devuelve <c>false</c> si no existía.</summary>
    bool Delete(string entryId);

    void Clear();
}

/// <summary>Importación de documentos desde la capa de aplicación.</summary>
public interface IDocumentImportService
{
    bool IsSupported(string path);
    Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default);
}
