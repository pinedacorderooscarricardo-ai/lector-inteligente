namespace Lector.Cli.Presentation;

/// <summary>
/// Entrada y salida de la consola detrás de un contrato: la aplicación y los
/// comandos se prueban con una consola falsa, sin depender de la consola real.
/// </summary>
public interface ICliConsole
{
    /// <summary>Salida estándar (resultados y mensajes informativos).</summary>
    TextWriter Out { get; }

    /// <summary>Salida de error (diagnóstico y errores de uso).</summary>
    TextWriter Error { get; }

    void Write(string text);

    void WriteLine(string? text = null);

    /// <summary>Línea leída del usuario; <c>null</c> cuando la entrada terminó.</summary>
    string? ReadLine();
}
