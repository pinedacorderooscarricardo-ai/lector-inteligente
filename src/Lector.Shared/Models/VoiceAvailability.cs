using Lector.Shared.Enums;

namespace Lector.Shared.Models;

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
