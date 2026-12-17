using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Infrastructure.Storage;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Gestiona voces locales, motores registrados, perfiles y disponibilidad sin conexión.
/// Una voz solo se considera local después de haber generado audio real no vacío con ella
/// (verificación por síntesis de prueba), nunca por el simple hecho de estar listada.
/// </summary>
public sealed class VoiceManager : IVoiceProfileStore
{
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly IDiagnosticsSink _diagnostics;
    private readonly VoiceEngineRegistry _engines;
    private readonly VoiceVerificationService _verification;
    private readonly VoiceCatalogReader _catalog;
    private readonly VoicePersistence _persistence;

    public VoiceManager(LocalStore store, TimeProvider? timeProvider = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator ?? new SpeechEngineCoordinator();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
        _persistence = new VoicePersistence(store);
        _verification = new VoiceVerificationService(_coordinator,
            timeProvider ?? TimeProvider.System, ReportError);
        _engines = new VoiceEngineRegistry(_verification.Invalidate, ReportError);
        _catalog = new VoiceCatalogReader(_engines, _verification, _coordinator, ReportError);
    }

    /// <summary>Señal de incidencias; la UI puede informar al usuario sin perder otras voces.</summary>
    public event EventHandler<SpeechError>? ErrorOccurred;

    /// <summary>Un suscriptor que lanza no debe romper el registro ni la enumeración de voces.</summary>
    private void ReportError(SpeechError error)
    {
        try
        {
            _diagnostics.Log(error.IsRecoverable ? DiagnosticLevel.Warning : DiagnosticLevel.Error,
                nameof(VoiceManager), $"{error.EngineId}: {error.Message}", error.Exception);
        }
        catch { /* un destino de diagnóstico no rompe el gestor */ }
        try { ErrorOccurred?.Invoke(this, error); }
        catch { /* un suscriptor no rompe el gestor */ }
    }

    /// <summary>Tiempo límite de cada prueba de síntesis; configurable en pruebas.</summary>
    public TimeSpan ProbeTimeout
    {
        get => _verification.ProbeTimeout;
        set => _verification.ProbeTimeout = value;
    }

    public int EngineCount => _engines.Count;
    public bool HasEngines => _engines.HasAny;
    public IReadOnlyList<string> RegisteredEngineIds => _engines.Ids;

    /// <summary>
    /// Registra un motor compatible. Devuelve <c>true</c> si se ha añadido o sustituido.
    /// Sustituir un motor por otra instancia con el mismo identificador invalida su caché:
    /// la nueva instancia debe verificar sus voces por sí misma.
    /// </summary>
    public bool RegisterEngine(ISpeechEngine engine) => _engines.Register(engine);

    /// <summary>Registro en lote: un motor que falla al construirse no impide registrar los demás.</summary>
    public int RegisterEngines(IEnumerable<ISpeechEngine> engines) => _engines.RegisterMany(engines);

    /// <summary>El punto de composición lo llama al arrancar: sin motores no hay sistema de voces.</summary>
    public void EnsureHasEngines() => _engines.EnsureHasEngines();

    public Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default) =>
        _catalog.GetVoicesAsync(ct);

    /// <summary>
    /// Comprueba realmente que una voz puede sintetizar audio local: selecciona la voz y
    /// genera una muestra corta con timeout. El resultado válido se cachea por motor+voz.
    /// Los fallos por excepción/timeout NO se cachean: son no concluyentes.
    /// </summary>
    public Task<bool> IsAvailableOfflineAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct = default) =>
        _verification.IsAvailableOfflineAsync(voice, engine, ct);

    /// <summary>Compatibilidad con el contrato anterior: usa la información declarada por el motor.</summary>
    public bool IsOffline(SpeechVoice voice, ISpeechEngine engine, string engineId) =>
        voice.IsOffline && !engine.RequiresInternet;

    /// <summary>
    /// Aplica y persiste una voz. Por defecto exige verificación offline; en modo no offline
    /// se permite seleccionar una voz listada, dejando claro su estado en la interfaz.
    /// </summary>
    public async Task SelectDefaultAsync(string voiceId, bool requireVerified = true,
        CancellationToken ct = default)
    {
        // Igual que SelectAvailableAsync: con una lectura en curso no se
        // enumera (la enumeración esperaría la reserva de reproducción durante
        // toda la lectura, bloqueando al llamador) ni se toca el motor. La
        // selección vuelve a intentarlo al detenerse; por debajo, la reserva
        // FailIfPlaybackActive de SelectAvailable sigue siendo la garantía.
        foreach (var engineId in _engines.Ids)
        {
            if (_coordinator.IsPlaybackActive(engineId))
                throw new SpeechEngineBusyException(engineId);
        }

        var voices = await GetVoicesAsync(ct).ConfigureAwait(false);
        var match = voices.FirstOrDefault(v =>
            string.Equals(v.Voice.Id, voiceId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new InvalidOperationException($"La voz '{voiceId}' ya no está disponible.");
        if (requireVerified && !match.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");

        await SelectAvailableAsync(match, requireVerified, ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Aplica una voz ya descubierta sin repetir la enumeración completa.
    /// <paramref name="persist"/> permite a la consola aplicar una voz sin escribir
    /// <c>DefaultVoiceId</c>/<c>DefaultEngineId</c>: allí <c>CliState</c> es el único
    /// dueño de la persistencia.
    /// </summary>
    public async Task SelectAvailableAsync(VoiceAvailability availability, bool requireVerified = true,
        bool persist = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(availability);

        if (requireVerified && !availability.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");
        if (!_engines.TryGet(availability.EngineId, out var engine))
            throw new InvalidOperationException($"El motor '{availability.EngineId}' ya no está registrado.");

        // Un cambio de voz no puede modificar la voz de una lectura activa: la
        // petición en curso ya capturó la suya. Se pospone con una explicación en
        // lugar de esperar a que acabe la lectura o de detenerla sin pedirlo.
        if (_coordinator.IsPlaybackActive(engine.Id))
            throw new SpeechEngineBusyException(engine.Id);

        // Primero se aplica el cambio en el motor: si falla, no debe quedar
        // persistida una voz que en realidad no está activa. La misma reserva que
        // usa la verificación impide cambiar la voz mientras hay una prueba.
        var lease = await _coordinator.AcquireVoiceOperationAsync(engine.Id,
            SpeechEngineVoiceAccess.FailIfPlaybackActive, ct).ConfigureAwait(false);
        try
        {
            await engine.SelectVoiceAsync(availability.Voice.Id, ct).ConfigureAwait(false);

            // Persistir dentro de la reserva: fuera, dos selecciones
            // concurrentes podrían guardar en orden inverso al aplicado y lo
            // persistido no coincidiría con la voz activa hasta el reinicio.
            if (persist)
                _persistence.PersistSelection(availability.Voice.Id, availability.EngineId);
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>Limpia la preferencia persistida cuando la voz desaparece del dispositivo.</summary>
    public void ClearDefaultVoice() => _persistence.ClearDefaults();

    public string? DefaultVoiceId => _persistence.DefaultVoiceId;

    /// <summary>Motor de la voz persistida (la identidad de una voz es motor+voz).</summary>
    public string? DefaultEngineId => _persistence.DefaultEngineId;

    /// <summary>Valida y guarda el perfil. No comprueba que la voz exista: eso ocurre al aplicarlo.</summary>
    public void SaveProfile(VoiceProfile profile) => _persistence.SaveProfile(profile);

    public IReadOnlyList<VoiceProfile> GetProfiles() => _persistence.GetProfiles();

    /// <summary>Perfil activo persistido, aplicable desde la interfaz.</summary>
    public VoiceProfile? GetActiveProfile() => _persistence.GetActiveProfile();

    public bool DeleteProfile(string profileId) => _persistence.DeleteProfile(profileId);

    public VoiceProfile? DuplicateProfile(string profileId, string? newName = null) =>
        _persistence.DuplicateProfile(profileId, newName);

    /// <summary>
    /// Aplica el perfil al motor real: selecciona su voz, fija velocidad, volumen y
    /// tono, y solo después persiste la selección. Antes solo se guardaba el id del
    /// perfil sin tocar el motor, así que «aplicar» no cambiaba la voz ni los parámetros.
    /// </summary>
    public async Task ApplyProfileAsync(VoiceProfile profile, CancellationToken ct = default)
    {
        VoicePersistence.ValidateProfile(profile);
        if (!_engines.TryGet(profile.EngineId, out var engine))
            throw new InvalidOperationException(
                $"El motor '{profile.EngineId}' del perfil ya no está registrado.");

        // Aplicar un perfil cambia voz, velocidad, volumen y tono: no puede hacerlo
        // sobre una lectura activa, que ya capturó esos parámetros.
        if (_coordinator.IsPlaybackActive(engine.Id))
            throw new SpeechEngineBusyException(engine.Id);

        // La voz del perfil debe existir hoy en ese motor y poder sintetizar
        // sin conexión (verificada), como exige SelectAvailableAsync: confiar
        // solo en que SelectVoiceAsync no lance dejaba pasar voces de red en
        // los motores que no las rechazan. Antes de tocar el motor ni persistir.
        var voices = await GetVoicesAsync(ct).ConfigureAwait(false);
        var match = voices.FirstOrDefault(v =>
            string.Equals(v.EngineId, profile.EngineId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(v.Voice.Id, profile.VoiceId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new InvalidOperationException(
                $"La voz '{profile.VoiceId}' del perfil ya no está disponible.");
        if (!match.IsAvailableOffline)
            throw new InvalidOperationException(
                "La voz del perfil no se ha verificado como local (sin conexión).");

        // La misma reserva que usa la verificación: no cambiar la voz mientras
        // se está probando o sintetizando con ella. La lectura pudo empezar
        // durante la enumeración anterior, así que se vuelve a comprobar.
        var lease = await _coordinator.AcquireVoiceOperationAsync(engine.Id,
            SpeechEngineVoiceAccess.FailIfPlaybackActive, ct).ConfigureAwait(false);
        try
        {
            // SelectVoiceAsync lanza si la voz ya no está instalada: en ese caso no
            // se persiste nada y el perfil guardado sigue intacto para reintentar.
            await engine.SelectVoiceAsync(profile.VoiceId, ct).ConfigureAwait(false);
            engine.SetRate(profile.Rate);
            engine.SetVolume(profile.Volume);
            engine.SetPitch(profile.Pitch);

            _persistence.PersistAppliedProfile(profile);
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>Descarta la verificación cacheada, de un motor o de todos.</summary>
    public void InvalidateVerification(string? engineId = null) => _verification.Invalidate(engineId);
}
