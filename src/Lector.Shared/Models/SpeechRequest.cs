namespace Lector.Shared.Models;

/// <summary>Solicitud de síntesis de voz enviada a un <c>ISpeechEngine</c>.</summary>
public sealed record SpeechRequest(
    string Text,
    string? VoiceId = null,
    double Rate = 1.0,
    double Volume = 1.0,
    double Pitch = 1.0,
    string? Culture = null)
{
    public SpeechRequest Validate()
    {
        if (string.IsNullOrWhiteSpace(Text))
            throw new ArgumentException("El texto de la solicitud no puede estar vacío.", nameof(Text));
        if (Rate is < 0.1 or > 5.0)
            throw new ArgumentOutOfRangeException(nameof(Rate), "La velocidad debe estar entre 0.1 y 5.0.");
        if (Volume is < 0.0 or > 1.0)
            throw new ArgumentOutOfRangeException(nameof(Volume), "El volumen debe estar entre 0.0 y 1.0.");
        if (Pitch is < 0.0 or > 2.0)
            throw new ArgumentOutOfRangeException(nameof(Pitch), "El tono debe estar entre 0.0 y 2.0.");
        return this;
    }
}
