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
        return status.TotalFragments == 0
            ? status.State.ToString()
            : $"{status.State} — fragmento {status.CurrentFragment + 1} de {status.TotalFragments}";
    }
}
