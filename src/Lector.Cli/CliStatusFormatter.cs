using Lector.Shared.Models;

namespace Lector.Cli;

/// <summary>
/// Texto del comando <c>estado</c>. En reposo no hay fragmentos: mostrar
/// "fragmento 1/0" confundía al usuario, así que la fracción solo aparece
/// cuando existe una lectura con fragmentos reales.
/// </summary>
public static class CliStatusFormatter
{
    public static string Format(PlaybackStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.TotalFragments == 0
            ? $"Estado: {status.State}"
            : $"Estado: {status.State} | fragmento {status.CurrentFragment + 1}/{status.TotalFragments}";
    }
}
