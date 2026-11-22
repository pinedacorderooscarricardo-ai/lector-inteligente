using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Infrastructure.Storage;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Gestiona voces locales, motores registrados, perfiles y disponibilidad sin conexión.
/// Una voz solo se considera local después de haber generado audio real no vacío con ella
/// (verificación por síntesis de prueba), nunca por el simple hecho de estar listada.
/// </summary>
public sealed class VoiceManager
{
    private const string ProbeText = "hola";
    private static readonly TimeSpan SuccessCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan InvalidAudioCacheTtl = TimeSpan.FromMinutes(1);

    private readonly LocalStore _store;
    private readonly ConcurrentDictionary<string, ISpeechEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VerificationEntry> _verification = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateGate = new();
    private string? _defaultVoiceId;

    public VoiceManager(LocalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _defaultVoiceId = store.GetSetting<string>("DefaultVoiceId");
    }

    /// <summary>Señal de incidencias; la UI puede informar al usuario sin perder otras voces.</summary>
    public event EventHandler<SpeechError>? ErrorOccurred;

    /// <summary>Tiempo límite de cada prueba de síntesis; configurable en pruebas.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public int EngineCount => _engines.Count;
    public bool HasEngines => !_engines.IsEmpty;
    public IReadOnlyList<string> RegisteredEngineIds => _engines.Keys.ToArray();

    /// <summary>
    /// Registra un motor compatible. Devuelve <c>true</c> si se ha añadido o sustituido.
    /// Sustituir un motor por otra instancia con el mismo identificador invalida su caché:
    /// la nueva instancia debe verificar sus voces por sí misma.
    /// </summary>
    public bool RegisterEngine(ISpeechEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (string.IsNullOrWhiteSpace(engine.Id))
            throw new ArgumentException("El identificador del motor no puede estar vacío.", nameof(engine));

        lock (_stateGate)
        {
            if (_engines.TryGetValue(engine.Id, out var existing))
            {
                if (ReferenceEquals(existing, engine))
                    return false;

                InvalidateVerification(engine.Id);
                _engines[engine.Id] = engine;
                return true;
            }

            _engines[engine.Id] = engine;
            return true;
        }
    }

    /// <summary>Registro en lote: un motor que falla al construirse no impide registrar los demás.</summary>
    public int RegisterEngines(IEnumerable<ISpeechEngine> engines)
    {
        ArgumentNullException.ThrowIfNull(engines);
        var registered = 0;
        foreach (var engine in engines)
        {
            try
            {
                if (RegisterEngine(engine))
                    registered++;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, new SpeechError("voice-manager",
                    $"No se pudo registrar el motor de voz: {ex.Message}", true, ex));
            }
        }
        return registered;
    }

    /// <summary>El punto de composición lo llama al arrancar: sin motores no hay sistema de voces.</summary>
    public void EnsureHasEngines()
    {
        if (HasEngines)
            return;

        var error = new SpeechError("voice-manager",
            "No hay motores de voz registrados. La selección de voz no está disponible.", false);
        ErrorOccurred?.Invoke(this, error);
        throw new InvalidOperationException(error.Message);
    }

    public async Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default)
    {
        // Snapshot: RegisterEngine y GetVoicesAsync pueden ejecutarse en hilos distintos.
        var engines = _engines.ToArray();
        if (engines.Length == 0)
        {
            ErrorOccurred?.Invoke(this, new SpeechError("voice-manager",
                "No hay motores de voz registrados en este dispositivo.", false));
            return Array.Empty<VoiceAvailability>();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byVoiceId = new Dictionary<string, VoiceAvailability>(StringComparer.OrdinalIgnoreCase);

        foreach (var (engineId, engine) in engines)
        {
            IReadOnlyList<SpeechVoice> voices;
            try
            {
                ct.ThrowIfCancellationRequested();
                voices = await engine.GetAvailableVoicesAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Un motor que no inicializa no impide ver las voces de los demás.
                ErrorOccurred?.Invoke(this, new SpeechError(engineId,
                    $"No se pudieron enumerar las voces de '{engineId}': {ex.Message}", true, ex));
                continue;
            }

            foreach (var voice in voices)
            {
                if (string.IsNullOrWhiteSpace(voice.Id) || !seen.Add($"{engineId}:{voice.Id}"))
                    continue;

                var outcome = await VerifyAsync(voice, engine, ct).ConfigureAwait(false);
                var availability = new VoiceAvailability(
                    Voice: voice,
                    EngineId: engineId,
                    IsAvailableOffline: outcome.Verified,
                    Platform: string.IsNullOrWhiteSpace(engine.Platform) ? voice.Platform ?? "Desconocida" : engine.Platform,
                    State: Classify(voice, engine, outcome),
                    VerificationError: outcome.Error,
                    IsInstalled: voice.IsInstalled,
                    IsDownloaded: voice.IsDownloaded,
                    RequiresInternet: voice.RequiresInternet ?? (engine.RequiresInternet ? true : null));

                // Misma voz expuesta por dos motores: gana la verificada como local.
                if (byVoiceId.TryGetValue(voice.Id, out var previous))
                {
                    if (availability.IsAvailableOffline && !previous.IsAvailableOffline)
                        byVoiceId[voice.Id] = availability;
                    continue;
                }
                byVoiceId[voice.Id] = availability;
            }
        }

        return byVoiceId.Values.ToArray();
    }

    private static VoiceAvailabilityState Classify(SpeechVoice voice, ISpeechEngine engine, VerificationOutcome outcome)
    {
        if (voice.RequiresInternet == true || engine.RequiresInternet)
            return VoiceAvailabilityState.RequiresInternet;
        if (outcome.Verified)
            return VoiceAvailabilityState.VerifiedOffline;
        if (outcome.Error is not null)
            return VoiceAvailabilityState.VerificationFailed;
        if (voice.IsInstalled == false)
            return VoiceAvailabilityState.Unavailable;
        return voice.IsOffline ? VoiceAvailabilityState.Installed : VoiceAvailabilityState.Unknown;
    }

    /// <summary>
    /// Comprueba realmente que una voz puede sintetizar audio local: selecciona la voz y
    /// genera una muestra corta con timeout. El resultado válido se cachea por motor+voz.
    /// Los fallos por excepción/timeout NO se cachean: son no concluyentes.
    /// </summary>
    public async Task<bool> IsAvailableOfflineAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct = default)
    {
        var outcome = await VerifyAsync(voice, engine, ct).ConfigureAwait(false);
        return outcome.Verified;
    }

    private async Task<VerificationOutcome> VerifyAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct)
    {
        if (!voice.IsOffline || engine.RequiresInternet || voice.RequiresInternet == true)
            return VerificationOutcome.NotAttempted();

        var key = $"{engine.Id}:{voice.Id}";
        var now = DateTimeOffset.UtcNow;
        if (_verification.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return new VerificationOutcome(cached.Verified, cached.Error, true);

        // Capturar el estado completo antes de tocar nada. La prueba nunca debe alterar
        // voz, velocidad, tono ni volumen del usuario, incluso si se cancela o falla.
        var keeper = engine as ISpeechEngineStateKeeper;
        var previousState = keeper?.CaptureState();
        var previousVoice = engine.CurrentVoiceId;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout > TimeSpan.Zero ? ProbeTimeout : TimeSpan.FromSeconds(5));

        Stream? audio = null;
        var attempted = false;
        VerificationOutcome outcome;
        try
        {
            await engine.SelectVoiceAsync(voice.Id, timeout.Token).ConfigureAwait(false);
            attempted = true;

            var probe = new SpeechRequest(ProbeText, voice.Id, Culture: voice.Culture);
            audio = await engine.SynthesizeAsync(probe, timeout.Token).ConfigureAwait(false);
            var valid = await AudioProbe.IsPlausibleAudioAsync(audio, timeout.Token).ConfigureAwait(false);

            outcome = valid
                ? VerificationOutcome.Success()
                : new VerificationOutcome(false, "La síntesis de prueba no generó audio válido.", true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var message = $"Tiempo de espera agotado al verificar la voz '{voice.Id}' de '{engine.Id}'.";
            ErrorOccurred?.Invoke(this, new SpeechError(engine.Id, message, true));
            outcome = new VerificationOutcome(false, message, false);
        }
        catch (Exception ex)
        {
            var message = $"No se pudo verificar la voz '{voice.Id}' de '{engine.Id}': {ex.Message}";
            ErrorOccurred?.Invoke(this, new SpeechError(engine.Id, message, true, ex));
            outcome = new VerificationOutcome(false, message, attempted);
        }
        finally
        {
            if (audio is not null)
            {
                try { await audio.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, new SpeechError(engine.Id,
                        $"No se pudo liberar el audio de prueba: {ex.Message}", true, ex));
                }
            }

            await RestoreAsync(engine, keeper, previousState, previousVoice).ConfigureAwait(false);
        }

        // Solo se cachea un resultado concluyente (se intentó síntesis y no hubo excepción).
        if (outcome.Attempted && outcome.Error is null)
        {
            var ttl = outcome.Verified ? SuccessCacheTtl : InvalidAudioCacheTtl;
            _verification[key] = new VerificationEntry(outcome.Verified, outcome.Error, now + ttl);
        }

        return outcome;
    }

    private async Task RestoreAsync(ISpeechEngine engine, ISpeechEngineStateKeeper? keeper,
        SpeechEngineState? state, string? previousVoice)
    {
        // Token propio: aunque el llamador cancelara la prueba, el motor debe quedar como estaba.
        using var restore = new CancellationTokenSource();
        restore.CancelAfter(ProbeTimeout > TimeSpan.Zero ? ProbeTimeout : TimeSpan.FromSeconds(5));
        try
        {
            if (keeper is not null && state is not null)
            {
                await keeper.RestoreStateAsync(state, restore.Token).ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrWhiteSpace(previousVoice) &&
                !string.Equals(previousVoice, engine.CurrentVoiceId, StringComparison.OrdinalIgnoreCase))
                await engine.SelectVoiceAsync(previousVoice, restore.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ErrorOccurred?.Invoke(this, new SpeechError(engine.Id,
                "Tiempo de espera agotado al restaurar el estado anterior del motor.", true));
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, new SpeechError(engine.Id,
                $"No se pudo restaurar el estado anterior del motor: {ex.Message}", true, ex));
        }
    }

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
        var voices = await GetVoicesAsync(ct).ConfigureAwait(false);
        var match = voices.FirstOrDefault(v =>
            string.Equals(v.Voice.Id, voiceId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new InvalidOperationException($"La voz '{voiceId}' ya no está disponible.");
        if (requireVerified && !match.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");

        await SelectAvailableAsync(match, requireVerified, ct).ConfigureAwait(false);
    }

    /// <summary>Aplica una voz ya descubierta sin repetir la enumeración completa.</summary>
    public async Task SelectAvailableAsync(VoiceAvailability availability, bool requireVerified = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(availability);

        if (requireVerified && !availability.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");
        if (!_engines.ContainsKey(availability.EngineId))
            throw new InvalidOperationException($"El motor '{availability.EngineId}' ya no está registrado.");

        _defaultVoiceId = availability.Voice.Id;
        lock (_stateGate)
        {
            _store.SetSetting("DefaultVoiceId", availability.Voice.Id);
            _store.SetSetting("DefaultEngineId", availability.EngineId);
        }

        var engine = _engines[availability.EngineId];
        await engine.SelectVoiceAsync(availability.Voice.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Limpia la preferencia persistida cuando la voz desaparece del dispositivo.</summary>
    public void ClearDefaultVoice()
    {
        _defaultVoiceId = null;
        lock (_stateGate)
        {
            _store.DeleteSetting("DefaultVoiceId");
            _store.DeleteSetting("DefaultEngineId");
        }
    }

    public string? DefaultVoiceId => _defaultVoiceId;

    public void SaveProfile(VoiceProfile profile) => _store.SaveProfile(profile);

    public IReadOnlyList<VoiceProfile> GetProfiles() => _store.GetProfiles();

    /// <summary>Perfil activo persistido, aplicable desde la interfaz.</summary>
    public VoiceProfile? GetActiveProfile()
    {
        var id = _store.GetSetting<string>("ActiveProfileId");
        return string.IsNullOrWhiteSpace(id) ? null : GetProfiles().FirstOrDefault(p => p.Id == id);
    }

    public void ApplyProfile(VoiceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _store.SetSetting("ActiveProfileId", profile.Id);
        _defaultVoiceId = profile.VoiceId;
        _store.SetSetting("DefaultVoiceId", profile.VoiceId);
        _store.SetSetting("DefaultEngineId", profile.EngineId);
    }

    /// <summary>Registra un paquete de voz local. El archivo queda registrado sin copiarlo.</summary>
    public void RegisterLocalVoicePackage(string packagePath, string voiceId, string culture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        if (!File.Exists(packagePath))
            throw new FileNotFoundException("El paquete de voz no existe.", packagePath);

        _store.SetSetting($"LocalVoice:{voiceId}", new LocalVoiceRegistration(voiceId, culture, packagePath));
    }

    public IReadOnlyList<LocalVoiceRegistration> GetRegisteredLocalVoices()
    {
        var result = new List<LocalVoiceRegistration>();
        foreach (var key in _store.GetSettingKeys("LocalVoice:"))
        {
            var registration = _store.GetSetting<LocalVoiceRegistration>(key);
            if (registration is not null)
                result.Add(registration);
        }
        return result;
    }

    /// <summary>Descarta la verificación cacheada, de un motor o de todos.</summary>
    public void InvalidateVerification(string? engineId = null)
    {
        if (string.IsNullOrWhiteSpace(engineId))
        {
            _verification.Clear();
            return;
        }

        var prefix = engineId + ":";
        foreach (var key in _verification.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            _verification.TryRemove(key, out _);
    }

    private sealed record VerificationEntry(bool Verified, string? Error, DateTimeOffset ExpiresAt);

    private sealed record VerificationOutcome(bool Verified, string? Error, bool Attempted)
    {
        public static VerificationOutcome NotAttempted() => new(false, null, false);
        public static VerificationOutcome Success() => new(true, null, true);
    }
}

/// <summary>Voz observable con todo lo que la plataforma pudo informar y el estado verificado.</summary>
public sealed record VoiceAvailability(
    SpeechVoice Voice,
    string EngineId,
    bool IsAvailableOffline,
    string Platform = "",
    VoiceAvailabilityState State = VoiceAvailabilityState.Unknown,
    string? VerificationError = null,
    bool? IsInstalled = null,
    bool? IsDownloaded = null,
    bool? RequiresInternet = null);

public sealed record LocalVoiceRegistration(string VoiceId, string Culture, string PackagePath);
