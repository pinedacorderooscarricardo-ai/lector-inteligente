using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>
/// Describe una voz de síntesis. Los campos opcionales (nullable) representan datos que
/// la plataforma no siempre expone: <c>null</c> significa "indeterminado", nunca "sí".
/// <c>NameIndicatesOnline</c> es solo una pista inferida del nombre (p. ej. voces SAPI
/// «Online»): puede excluir la voz del modo sin conexión, pero nunca certificarla como
/// local; eso exige la síntesis de prueba real.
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
    bool? RequiresInternet = null,
    bool? NameIndicatesOnline = null)
{
    public override string ToString() => DisplayName;
}
