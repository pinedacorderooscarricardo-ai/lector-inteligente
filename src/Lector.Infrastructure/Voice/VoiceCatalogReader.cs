using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Enumera las voces de los motores registrados, las verifica y construye la
/// disponibilidad final. Un motor que falla no oculta las voces de los demás y,
/// si dos motores exponen la misma voz, gana la verificada como local.
/// </summary>
internal sealed class VoiceCatalogReader
{
    private readonly VoiceEngineRegistry _engines;
    private readonly VoiceVerificationService _verification;
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly Action<SpeechError> _reportError;

    public VoiceCatalogReader(VoiceEngineRegistry engines, VoiceVerificationService verification,
        ISpeechEngineCoordinator coordinator, Action<SpeechError> reportError)
    {
        _engines = engines ?? throw new ArgumentNullException(nameof(engines));
        _verification = verification ?? throw new ArgumentNullException(nameof(verification));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
    }

    public async Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default)
    {
        // Snapshot: RegisterEngine y GetVoicesAsync pueden ejecutarse en hilos distintos.
        var engines = _engines.Snapshot();
        if (engines.Length == 0)
        {
            _reportError(new SpeechError("voice-manager",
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
                // Enumerar también es una operación del catálogo: no debe competir
                // con una lectura por el sintetizador. La reserva se limita a la
                // enumeración; cada voz se verifica después con su propia reserva.
                using (await _coordinator.AcquireVoiceOperationAsync(engineId,
                    SpeechEngineVoiceAccess.WaitForPlayback, ct).ConfigureAwait(false))
                {
                    voices = await engine.GetAvailableVoicesAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Un motor que no inicializa no impide ver las voces de los demás.
                _reportError(new SpeechError(engineId,
                    $"No se pudieron enumerar las voces de '{engineId}': {UserFacingErrors.Describe(ex)}", true, ex));
                continue;
            }

            foreach (var voice in voices)
            {
                if (string.IsNullOrWhiteSpace(voice.Id) || !seen.Add($"{engineId}:{voice.Id}"))
                    continue;

                var outcome = await _verification.VerifyAsync(voice, engine, ct).ConfigureAwait(false);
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

    private static VoiceAvailabilityState Classify(SpeechVoice voice, ISpeechEngine engine,
        VerificationOutcome outcome)
    {
        if (voice.RequiresInternet == true || voice.NameIndicatesOnline == true || engine.RequiresInternet)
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
}
