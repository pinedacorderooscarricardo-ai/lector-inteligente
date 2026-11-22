using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Gestiona voces locales, motores registrados, perfiles y disponibilidad sin conexión.
/// Una voz solo se considera local después de haber generado audio real con ella
/// (verificación por síntesis de prueba), nunca por el simple hecho de estar listada.
/// </summary>
public sealed class VoiceManager
{
    private const string ProbeText = "hola";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly LocalStore _store;
    private readonly Dictionary<string, ISpeechEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _offlineCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _defaultVoiceId;

    public VoiceManager(LocalStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _defaultVoiceId = store.GetSetting<string>("DefaultVoiceId");
    }

    /// <summary>Señal de incidencias de enumeración; la UI puede informar al usuario.</summary>
    public event EventHandler<SpeechError>? ErrorOccurred;

    public void RegisterEngine(ISpeechEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        // El mismo motor puede entregarse varias veces desde el contenedor de DI.
        if (_engines.TryGetValue(engine.Id, out var existing) && ReferenceEquals(existing, engine))
            return;
        _engines[engine.Id] = engine;
    }

    public async Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default)
    {
        var result = new List<VoiceAvailability>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (engineId, engine) in _engines)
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

                var offline = false;
                try
                {
                    offline = await IsAvailableOfflineAsync(voice, engine, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, new SpeechError(engineId,
                        $"No se pudo verificar la voz '{voice.Id}': {ex.Message}", true, ex));
                }

                result.Add(new VoiceAvailability(voice, engineId, offline));
            }
        }

        return result;
    }

    /// <summary>
    /// Comprueba realmente que una voz puede sintetizar audio local: selecciona la voz
    /// y genera una muestra corta. El resultado se cachea por motor+voz.
    /// </summary>
    public async Task<bool> IsAvailableOfflineAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct = default)
    {
        if (!voice.IsOffline || engine.RequiresInternet)
            return false;

        var key = $"{engine.Id}:{voice.Id}";
        if (_offlineCache.TryGetValue(key, out var cached))
            return cached;

        // La prueba selecciona la voz candidata en el motor. Hay que devolver la voz
        // que había antes, incluso si la síntesis falla o se cancela: verificar una
        // voz nunca debe cambiar la configuración de reproducción del usuario.
        var previousVoice = engine.CurrentVoiceId;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout);

        Stream? audio = null;
        var verified = false;
        try
        {
            await engine.SelectVoiceAsync(voice.Id, timeout.Token).ConfigureAwait(false);
            audio = await engine.SynthesizeAsync(
                new SpeechRequest(ProbeText, voice.Id, Culture: voice.Culture), timeout.Token)
                .ConfigureAwait(false);

            verified = audio is { CanRead: true };
            if (verified && audio.CanSeek)
                verified = audio.Length > 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            verified = false;
        }
        finally
        {
            if (audio is not null)
            {
                try { await audio.DisposeAsync().ConfigureAwait(false); }
                catch { /* la liberación nunca debe ocultar el resultado de la prueba */ }
            }
            await RestoreVoiceAsync(engine, previousVoice).ConfigureAwait(false);
        }

        _offlineCache[key] = verified;
        return verified;
    }

    private async Task RestoreVoiceAsync(ISpeechEngine engine, string? previousVoice)
    {
        if (string.IsNullOrWhiteSpace(previousVoice) ||
            string.Equals(previousVoice, engine.CurrentVoiceId, StringComparison.OrdinalIgnoreCase))
            return;

        // Se usa un token propio: aunque el llamador cancelara la prueba, la voz del
        // motor debe quedar como estaba. La restauración es best-effort y acotada.
        using var restore = new CancellationTokenSource();
        restore.CancelAfter(ProbeTimeout);
        try
        {
            await engine.SelectVoiceAsync(previousVoice, restore.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Se reporta en lugar de silenciar un fallo de restauración.
            ErrorOccurred?.Invoke(this, new SpeechError(engine.Id,
                $"No se pudo restaurar la voz anterior '{previousVoice}': {ex.Message}", true, ex));
        }
    }

    /// <summary>Compatibilidad con el contrato anterior: usa la información declarada por el motor.</summary>
    public bool IsOffline(SpeechVoice voice, ISpeechEngine engine, string engineId) =>
        voice.IsOffline && !engine.RequiresInternet;

    public async Task SelectDefaultAsync(string voiceId, CancellationToken ct = default)
    {
        var voices = await GetVoicesAsync(ct).ConfigureAwait(false);
        var match = voices.FirstOrDefault(v => v.Voice.Id == voiceId);
        if (match is null)
            throw new InvalidOperationException($"La voz '{voiceId}' no está disponible.");
        if (!match.IsAvailableOffline)
            throw new InvalidOperationException("La voz seleccionada no se ha verificado como local.");

        _defaultVoiceId = voiceId;
        _store.SetSetting("DefaultVoiceId", voiceId);

        if (_engines.TryGetValue(match.EngineId, out var engine))
            await engine.SelectVoiceAsync(voiceId, ct).ConfigureAwait(false);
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

    /// <summary>Descarta la verificación cacheada (útil al cambiar voces del sistema).</summary>
    public void InvalidateVerification() => _offlineCache.Clear();
}

public sealed record VoiceAvailability(SpeechVoice Voice, string EngineId, bool IsAvailableOffline);

public sealed record LocalVoiceRegistration(string VoiceId, string Culture, string PackagePath);
