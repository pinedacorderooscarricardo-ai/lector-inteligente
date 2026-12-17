namespace Lector.Shared.Errors;

/// <summary>
/// El motor está reservado por una lectura en curso y la operación de voz no puede
/// cambiar sus recursos. La interfaz lo traduce a una instrucción explícita al
/// usuario (detener la lectura) en lugar de dejar el cambio a medias.
/// </summary>
public sealed class SpeechEngineBusyException : InvalidOperationException
{
    public SpeechEngineBusyException(string engineId)
        : base("El motor de voz está ocupado por una lectura en curso. Detén la lectura para cambiar la voz.")
    {
        EngineId = engineId;
    }

    /// <summary>Motor que rechazó la operación.</summary>
    public string EngineId { get; }
}
