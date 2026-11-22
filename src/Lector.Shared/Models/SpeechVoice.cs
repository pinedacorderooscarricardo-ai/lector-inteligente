using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>Describe una voz de síntesis disponible localmente.</summary>
public sealed record SpeechVoice(
    string Id,
    string Name,
    string Culture,
    string DisplayName,
    bool IsOffline,
    VoiceGender Gender = VoiceGender.Neutral,
    bool IsNeural = false,
    string EngineId = "")
{
    public override string ToString() => DisplayName;
}
