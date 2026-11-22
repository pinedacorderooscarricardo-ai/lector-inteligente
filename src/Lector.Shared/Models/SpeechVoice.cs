using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>
/// Describe una voz de síntesis. Los campos opcionales (nullable) representan datos que
/// la plataforma no siempre expone: <c>null</c> significa "indeterminado", nunca "sí".
/// </summary>
public sealed record SpeechVoice(
    string Id,
    string Name,
    string Culture,
    string DisplayName,
    bool IsOffline,
    VoiceGender Gender = VoiceGender.Neutral,
    bool IsNeural = false,
    string EngineId = "",
    string? Language = null,
    string? Platform = null,
    bool? IsInstalled = null,
    bool? IsDownloaded = null,
    bool? RequiresInternet = null)
{
    public override string ToString() => DisplayName;
}
