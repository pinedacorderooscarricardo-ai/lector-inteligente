using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Infrastructure.Storage;
using Lector.Shared.Enums;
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
    private const string ProbeText = "hola";
    private static readonly TimeSpan SuccessCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan InvalidAudioCacheTtl = TimeSpan.FromMinutes(1);

    private readonly LocalStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ISpeechEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VerificationEntry> _verification = new(StringComparer.OrdinalIgnoreCase);
    // Una prueba de voz selecciona el motor y sintetiza con él: dos verificaciones
    // del mismo motor en paralelo se pisarían la voz y el estado restaurado.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _engineGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateGate = new();
    private string? _defaultVoiceId;
    private string? _defaultEngineId;

    public VoiceManager(LocalStore store, TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _defaultVoiceId = store.GetSetting<string>("DefaultVoiceId");
        _defaultEngineId = store.GetSetting<string>("DefaultEngineId");
    }

    /// <summary>Señal de incidencias; la UI puede informar al usuario sin perder otras voces.</summary>
    public event EventHandler<SpeechError>? ErrorOccurred;

    /// <summary>Un suscriptor que lanza no debe romper el registro ni la enumeración de voces.</summary>
    private void ReportError(SpeechError error)
    {
        try { ErrorOccurred?.Invoke(this, error); }
        catch { /* un suscriptor no rompe el gestor */ }
    }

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
                ReportError(new SpeechError("voice-manager",
                    $"No se pudo registrar el motor de voz: {UserFacingErrors.Describe(ex)}", true, ex));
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
        ReportError(error);
        // NotSupportedException conserva el mensaje redactado en UserFacingErrors.Describe;
        // InvalidOperationException se sustituye por un texto genérico en la CLI.
        throw new NotSupportedException(error.Message);
    }

    public async Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default)
    {
        // Snapshot: RegisterEngine y GetVoicesAsync pueden ejecutarse en hilos distintos.
        var engines = _engines.ToArray();
        if (engines.Length == 0)
        {
            ReportError(new SpeechError("voice-manager",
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
                ReportError(new SpeechError(engineId,
                    $"No se pudieron enumerar las voces de '{engineId}': {UserFacingErrors.Describe(ex)}", true, ex));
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
        if (outcome.Error is not null && outcome.Conclusive)
            return VoiceAvailabilityState.VerificationFailed;
        // Error no concluyente (timeout/excepción sin audio intentado): la
        // verificación no terminó, así que el estado es Unknown, nunca
        // «fallida» — una voz lenta no es una voz inválida.
        if (outcome.Error is not null)
            return VoiceAvailabilityState.Unknown;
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
        if (TryGetCachedVerification(key, out var cached))
            return cached;

        // Una sola prueba por motor a la vez. Si dos llamadas llegan juntas, la
        // segunda espera y reutiliza el resultado en lugar de repetir la síntesis.
        var gate = _engineGates.GetOrAdd(engine.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryGetCachedVerification(key, out cached))
                return cached;

            var outcome = await ProbeAsync(voice, engine, ct).ConfigureAwait(false);

            // Solo se cachea un resultado concluyente. Un audio inválido también lo es:
            // en ese caso debe aplicarse el TTL corto en lugar de repetir la prueba.
            if (outcome.Conclusive)
            {
                var ttl = outcome.Verified ? SuccessCacheTtl : InvalidAudioCacheTtl;
                _verification[key] = new VerificationEntry(outcome.Verified, outcome.Error,
                    _timeProvider.GetUtcNow() + ttl);
            }

            return outcome;
        }
        finally
        {
            gate.Release();
        }
    }

    private bool TryGetCachedVerification(string key, out VerificationOutcome outcome)
    {
        if (_verification.TryGetValue(key, out var cached) &&
            cached.ExpiresAt > _timeProvider.GetUtcNow())
        {
            outcome = new VerificationOutcome(cached.Verified, cached.Error, true, true);
            return true;
        }

        outcome = VerificationOutcome.NotAttempted();
        return false;
    }

    private async Task<VerificationOutcome> ProbeAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct)
    {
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
                : new VerificationOutcome(false, "La síntesis de prueba no generó audio válido.", true, true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var message = $"Tiempo de espera agotado al verificar la voz '{voice.Id}' de '{engine.Id}'.";
            ReportError(new SpeechError(engine.Id, message, true));
            outcome = new VerificationOutcome(false, message, false, false);
        }
        catch (Exception ex)
        {
            var message = $"No se pudo verificar la voz '{voice.Id}' de '{engine.Id}': {UserFacingErrors.Describe(ex)}";
            ReportError(new SpeechError(engine.Id, message, true, ex));
            outcome = new VerificationOutcome(false, message, attempted, false);
        }
        finally
        {
            if (audio is not null)
            {
                try { await audio.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    ReportError(new SpeechError(engine.Id,
                        $"No se pudo liberar el audio de prueba: {UserFacingErrors.Describe(ex)}", true, ex));
                }
            }

            await RestoreAsync(engine, keeper, previousState, previousVoice).ConfigureAwait(false);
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
            ReportError(new SpeechError(engine.Id,
                "Tiempo de espera agotado al restaurar el estado anterior del motor.", true));
        }
        catch (Exception ex)
        {
            ReportError(new SpeechError(engine.Id,
                $"No se pudo restaurar el estado anterior del motor: {UserFacingErrors.Describe(ex)}", true, ex));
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

    /// <summary>
    /// Aplica una voz ya descubierta sin repetir la enumeración completa.
    /// <paramref name="persist"/> permite a la consola aplicar una voz sin escribir
    /// <c>DefaultVoiceId</c>/<c>DefaultEngineId</c>: allí <c>CliState</c> es el único
    /// dueño de la persistencia.
    /// </summary>
    public async Task SelectAvailableAsync(VoiceAvailability availability, bool requireVerified = true,
        CancellationToken ct = default, bool persist = true)
    {
        ArgumentNullException.ThrowIfNull(availability);

        if (requireVerified && !availability.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");
        if (!_engines.TryGetValue(availability.EngineId, out var engine))
            throw new InvalidOperationException($"El motor '{availability.EngineId}' ya no está registrado.");

        // Primero se aplica el cambio en el motor: si falla, no debe quedar
        // persistida una voz que en realidad no está activa. La compuerta es la misma
        // que usa la verificación para no cambiar la voz mientras hay una prueba.
        var gate = _engineGates.GetOrAdd(engine.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await engine.SelectVoiceAsync(availability.Voice.Id, ct).ConfigureAwait(false);

            // Persistir dentro de la compuerta: fuera, dos selecciones
            // concurrentes podrían guardar en orden inverso al aplicado y lo
            // persistido no coincidiría con la voz activa hasta el reinicio.
            if (persist)
            {
                lock (_stateGate)
                {
                    // Voz y motor se guardan juntos: una escritura parcial dejaría una
                    // selección imposible de resolver al siguiente arranque. Elegir la
                    // voz a mano desactiva el perfil activo (ya no describe la voz real).
                    _store.SetSettings(
                        ("DefaultVoiceId", availability.Voice.Id),
                        ("DefaultEngineId", availability.EngineId),
                        ("ActiveProfileId", string.Empty));
                    _defaultVoiceId = availability.Voice.Id;
                    _defaultEngineId = availability.EngineId;
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Limpia la preferencia persistida cuando la voz desaparece del dispositivo.</summary>
    public void ClearDefaultVoice()
    {
        lock (_stateGate)
        {
            // Una sola transacción: voz, motor y perfil activo dejan de existir juntos.
            _store.DeleteSettings("DefaultVoiceId", "DefaultEngineId", "ActiveProfileId");
            _defaultVoiceId = null;
            _defaultEngineId = null;
        }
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
        _store.SaveProfile(copy);
        return copy;
    }

    /// <summary>
    /// Aplica el perfil al motor real: selecciona su voz, fija velocidad, volumen y
    /// tono, y solo después persiste la selección. Antes solo se guardaba el id del
    /// perfil sin tocar el motor, así que «aplicar» no cambiaba la voz ni los parámetros.
    /// </summary>
    public async Task ApplyProfileAsync(VoiceProfile profile, CancellationToken ct = default)
    {
        ValidateProfile(profile);
        if (!_engines.TryGetValue(profile.EngineId, out var engine))
            throw new InvalidOperationException(
                $"El motor '{profile.EngineId}' del perfil ya no está registrado.");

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

        // La misma compuerta que usa la verificación: no cambiar la voz mientras
        // se está probando o sintetizando con ella.
        var gate = _engineGates.GetOrAdd(engine.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // SelectVoiceAsync lanza si la voz ya no está instalada: en ese caso no
            // se persiste nada y el perfil guardado sigue intacto para reintentar.
            await engine.SelectVoiceAsync(profile.VoiceId, ct).ConfigureAwait(false);
            engine.SetRate(profile.Rate);
            engine.SetVolume(profile.Volume);
            engine.SetPitch(profile.Pitch);

            lock (_stateGate)
            {
                // Perfil activo y voz por defecto forman una sola unidad lógica.
                _store.SetSettings(
                    ("ActiveProfileId", profile.Id),
                    ("DefaultVoiceId", profile.VoiceId),
                    ("DefaultEngineId", profile.EngineId));
                _defaultVoiceId = profile.VoiceId;
                _defaultEngineId = profile.EngineId;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Un perfil inválido nunca llega al almacén ni al motor: Id, nombre, voz y motor
    /// son obligatorios y los parámetros deben estar en el rango que los motores admiten.
    /// </summary>
    private static void ValidateProfile(VoiceProfile profile)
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

    /// <summary>
    /// <c>Conclusive</c> indica que se pudo completar la prueba (con audio válido o
    /// inválido), frente a un timeout/excepción que no dice nada de la voz.
    /// </summary>
    private sealed record VerificationOutcome(
        bool Verified, string? Error, bool Attempted, bool Conclusive)
    {
        public static VerificationOutcome NotAttempted() => new(false, null, false, false);
        public static VerificationOutcome Success() => new(true, null, true, true);
    }
}
