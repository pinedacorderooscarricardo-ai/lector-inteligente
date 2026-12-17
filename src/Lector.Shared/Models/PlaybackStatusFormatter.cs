using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>
/// Texto del estado de reproducción. En reposo no hay fragmentos: mostrar
/// "fragmento 1/0" confundía al usuario, así que la fracción solo aparece
/// cuando existe una lectura con fragmentos reales.
/// </summary>
public static class PlaybackStatusFormatter
{
    /// <summary>Formato del comando <c>estado</c> de la consola.</summary>
    public static string Full(PlaybackStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.TotalFragments == 0
            ? $"Estado: {status.State}"
            : $"Estado: {status.State} | fragmento {status.CurrentFragment + 1}/{status.TotalFragments}";
    }

    /// <summary>Formato compacto de la barra de estado de la interfaz.</summary>
    public static string Compact(PlaybackStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var label = StateLabel(status.State);
        return status.TotalFragments == 0
            ? label
            : $"{label} — fragmento {status.CurrentFragment + 1} de {status.TotalFragments}";
    }

    /// <summary>
    /// La interfaz está en español; la CLI conserva los nombres técnicos del enum
    /// en <see cref="Full"/> para no romper su contrato.
    /// </summary>
    private static string StateLabel(PlaybackState state) => state switch
    {
        PlaybackState.Idle => "Listo",
        PlaybackState.Initializing => "Inicializando…",
        PlaybackState.Preparing => "Preparando…",
        PlaybackState.Playing => "Reproduciendo",
        PlaybackState.Paused => "En pausa",
        PlaybackState.Buffering => "Cargando…",
        PlaybackState.Stopping => "Deteniendo…",
        PlaybackState.Stopped => "Detenido",
        PlaybackState.Completed => "Lectura completada",
        PlaybackState.Failed or PlaybackState.Error => "Error",
        _ => state.ToString()
    };
}
