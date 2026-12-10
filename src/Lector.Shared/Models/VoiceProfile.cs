namespace Lector.Shared.Models;

/// <summary>
/// Perfil de voz persistible: voz y motor elegidos más los parámetros de síntesis
/// admitidos por el motor. Vive en Shared para que la UI y los contratos de Core
/// puedan usarlo sin depender de la capa de almacenamiento.
/// </summary>
public sealed record VoiceProfile(string Id, string Name, string VoiceId, string EngineId,
    double Rate, double Volume, double Pitch);
