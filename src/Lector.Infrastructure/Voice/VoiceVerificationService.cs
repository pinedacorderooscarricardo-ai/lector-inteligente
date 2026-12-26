using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Core.Speech;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// <c>Conclusive</c> indica que se pudo completar la prueba (con audio válido o
/// inválido), frente a un timeout/excepción que no dice nada de la voz.
/// </summary>
internal sealed record VerificationOutcome(
    bool Verified, string? Error, bool Attempted, bool Conclusive)
{
    public static VerificationOutcome NotAttempted() => new(false, null, false, false);
    public static VerificationOutcome Success() => new(true, null, true, true);
}

/// <summary>
/// Prueba real de síntesis por voz con caché por motor+voz y restauración del
/// estado previo del motor. Los fallos no concluyentes (timeout/excepción) no se
/// cachean; un audio inválido sí, con TTL corto.
/// </summary>
internal sealed class VoiceVerificationService
{
    private const string ProbeText = "hola";
    private static readonly TimeSpan SuccessCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan InvalidAudioCacheTtl = TimeSpan.FromMinutes(1);

    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly TimeProvider _timeProvider;
    private readonly Action<SpeechError> _reportError;
    private readonly ConcurrentDictionary<string, VerificationEntry> _verification =
        new(StringComparer.OrdinalIgnoreCase);
    private long _verificationVersion;

    public VoiceVerificationService(ISpeechEngineCoordinator coordinator, TimeProvider timeProvider,
        Action<SpeechError> reportError)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
    }

    /// <summary>Tiempo límite de cada prueba de síntesis; configurable en pruebas.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public async Task<bool> IsAvailableOfflineAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct = default)
    {
        var outcome = await VerifyAsync(voice, engine, ct).ConfigureAwait(false);
        return outcome.Verified;
    }

    public async Task<VerificationOutcome> VerifyAsync(SpeechVoice voice, ISpeechEngine engine,
        CancellationToken ct)
    {
        if (!voice.IsOffline || engine.RequiresInternet || voice.RequiresInternet == true
            || voice.NameIndicatesOnline == true)
            return VerificationOutcome.NotAttempted();

        var key = $"{engine.Id}:{voice.Id}";
        if (TryGetCachedVerification(key, out var cached))
            return cached;

        // Una sola prueba por motor a la vez, y ninguna mientras hay reproducción.
        // La espera es asíncrona y cancelable; si dos llamadas llegan juntas, la
        // segunda espera y reutiliza el resultado en lugar de repetir la síntesis.
        var lease = await _coordinator.AcquireVoiceOperationAsync(engine.Id,
            SpeechEngineVoiceAccess.WaitForPlayback, ct).ConfigureAwait(false);
        try
        {
            if (TryGetCachedVerification(key, out cached))
                return cached;

            // Una invalidación durante la prueba (p. ej. RegisterEngine o
            // «Actualizar voces») no debe dejar cacheado un resultado viejo.
            var version = Volatile.Read(ref _verificationVersion);
            var outcome = await ProbeAsync(voice, engine, ct).ConfigureAwait(false);

            // Solo se cachea un resultado concluyente. Un audio inválido también lo es:
            // en ese caso debe aplicarse el TTL corto en lugar de repetir la prueba.
            if (outcome.Conclusive && version == Volatile.Read(ref _verificationVersion))
            {
                var ttl = outcome.Verified ? SuccessCacheTtl : InvalidAudioCacheTtl;
                _verification[key] = new VerificationEntry(outcome.Verified, outcome.Error,
                    _timeProvider.GetUtcNow() + ttl);
            }

            return outcome;
        }
        finally
        {
            // El contrato de IDisposable se cumple también si ProbeAsync lanza o
            // si el llamador cancela: la compuerta nunca queda tomada.
            lease.Dispose();
        }
    }

    /// <summary>Descarta la verificación cacheada, de un motor o de todos.</summary>
    public void Invalidate(string? engineId = null)
    {
        // Una prueba en vuelo capturó la versión anterior y no repoblará la caché
        // con un resultado que ya se consideraba obsoleto al invalidar.
        Interlocked.Increment(ref _verificationVersion);

        if (string.IsNullOrWhiteSpace(engineId))
        {
            _verification.Clear();
            return;
        }

        var prefix = engineId + ":";
        foreach (var key in _verification.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            _verification.TryRemove(key, out _);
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
            _reportError(new SpeechError(engine.Id, message, true));
            outcome = new VerificationOutcome(false, message, false, false);
        }
        catch (Exception ex)
        {
            var message = $"No se pudo verificar la voz '{voice.Id}' de '{engine.Id}': {UserFacingErrors.Describe(ex)}";
            _reportError(new SpeechError(engine.Id, message, true, ex));
            outcome = new VerificationOutcome(false, message, attempted, false);
        }
        finally
        {
            if (audio is not null)
            {
                try { await audio.DisposeAsync().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    _reportError(new SpeechError(engine.Id,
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
            _reportError(new SpeechError(engine.Id,
                "Tiempo de espera agotado al restaurar el estado anterior del motor.", true));
        }
        catch (Exception ex)
        {
            _reportError(new SpeechError(engine.Id,
                $"No se pudo restaurar el estado anterior del motor: {UserFacingErrors.Describe(ex)}", true, ex));
        }
    }

    private sealed record VerificationEntry(bool Verified, string? Error, DateTimeOffset ExpiresAt);
}
