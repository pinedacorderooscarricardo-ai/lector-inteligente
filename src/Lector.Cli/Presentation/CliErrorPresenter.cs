using Lector.Cli.Configuration;
using Lector.Shared.Errors;

namespace Lector.Cli.Presentation;

/// <summary>
/// Punto único de los mensajes de error de la consola: ni los comandos ni el
/// despacho formatean errores por su cuenta ni escriben directamente en stderr.
/// </summary>
public sealed class CliErrorPresenter
{
    private readonly ICliConsole _console;

    public CliErrorPresenter(ICliConsole console)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    /// <summary>Error de una opción mal usada, ya redactado por el parser.</summary>
    public void ShowOptionError(string message) => _console.Error.WriteLine(message);

    /// <summary>Uso esperado del comando cuando faltan argumentos.</summary>
    public void ShowUsage(string usage) => _console.Error.WriteLine($"Uso: {usage}");

    public void ShowUnknownCommand(string command) =>
        _console.Error.WriteLine($"Comando desconocido: '{command}'.");

    public void ShowRateOutOfRange() =>
        _console.Error.WriteLine($"La velocidad debe estar en el rango {CliOptionValidator.RateRange}.");

    public void ShowVolumeOutOfRange() =>
        _console.Error.WriteLine($"El volumen debe estar en el rango {CliOptionValidator.VolumeRange}.");

    /// <summary>Excepción no controlada, traducida al mensaje que ve el usuario.</summary>
    public void ShowException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _console.Error.WriteLine($"Error: {UserFacingErrors.Describe(exception)}");
    }
}
