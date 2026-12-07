using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>Opción estable del selector: la identidad es VoiceId+EngineId, nunca el texto visible.</summary>
public sealed record VoiceOption(string Key, string Label, VoiceAvailability Availability)
{
    public string VoiceId => Availability.Voice.Id;
}

/// <summary>
/// Textos de presentación de las voces. Vive en Shared para poder probar la lógica de
/// reconciliación sin MAUI ni una interfaz gráfica.
/// </summary>
public static class VoicePresentation
{
    public static string BuildStatus(IReadOnlyList<VoiceAvailability> available,
        IReadOnlyList<VoiceOption> options, bool restored, string currentStatus, bool reconciled)
    {
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(currentStatus);

        if (reconciled)
            return currentStatus;

        if (available.Count == 0 || options.Count == 0)
        {
            if (available.Any(v => v.State == VoiceAvailabilityState.RequiresInternet))
                return "Todas las voces requieren conexión; no hay alternativa local.";
            if (available.Count > 0)
                return "Ninguna voz superó la verificación local; no se puede garantizar uso sin Internet.";
            return "No hay voces locales verificadas en este dispositivo.";
        }

        return restored
            ? $"{options.Count} voz/voces disponibles."
            : $"{options.Count} voz/voces disponibles. Se seleccionó la primera de forma automática.";
    }

    public static string KeyOf(VoiceAvailability voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        return $"{voice.EngineId}:{voice.Voice.Id}";
    }

    public static string LabelOf(VoiceAvailability voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        return $"{voice.Voice.Name} ({voice.Voice.Culture}) · {voice.Platform}" +
            (voice.State == VoiceAvailabilityState.VerifiedOffline ? " · local" : string.Empty);
    }

    public static string StateText(VoiceAvailabilityState state) => state switch
    {
        VoiceAvailabilityState.VerifiedOffline => "verificada offline",
        VoiceAvailabilityState.Installed => "instalada (sin verificar)",
        VoiceAvailabilityState.RequiresInternet => "requiere conexión",
        VoiceAvailabilityState.VerificationFailed => "verificación fallida",
        VoiceAvailabilityState.Unavailable => "no disponible",
        _ => "estado indeterminado"
    };
}
