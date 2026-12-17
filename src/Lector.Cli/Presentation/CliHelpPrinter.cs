using Lector.Cli.Commands;

namespace Lector.Cli.Presentation;

/// <summary>
/// Presenta el banner y la ayuda de la consola. La lista de comandos se genera
/// del registro: un comando nuevo aparece aquí sin editar este archivo. Las
/// opciones, los ejemplos y los códigos de salida son estables y se documentan
/// en un único lugar.
/// </summary>
public sealed class CliHelpPrinter
{
    private readonly ICliConsole _console;

    public CliHelpPrinter(ICliConsole console)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    public void PrintBanner()
    {
        _console.WriteLine("==============================================");
        _console.WriteLine("  Lector Inteligente - consola (sin conexion)");
        _console.WriteLine("==============================================");
        _console.WriteLine("Escribe 'ayuda' para ver los comandos y 'salir' para terminar.");
        _console.WriteLine();
    }

    public void Print(IReadOnlyList<CliCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        _console.WriteLine("Uso: Lector [comando] [opciones]");
        _console.WriteLine();
        _console.WriteLine("Comandos:");
        var width = commands.Count == 0
            ? 22
            : Math.Max(22, commands.Max(command => command.Usage.Length) + 2);
        foreach (var command in commands)
            _console.WriteLine($"  {command.Usage.PadRight(width)}{command.Summary}");
        _console.WriteLine();
        _console.WriteLine("""
            Opciones:
              -n, --sin-hablar        No reproducir audio (solo mostrar el texto hablado)
                  --codigo            Forzar interpretación como código fuente
                  --texto             Forzar lectura como texto plano
                  --modo-codigo <natural|explicacion|tecnico>
                  --cultura <es|en>
                  --simbolos <omitir|interpretar|literal|verbatim>
                  --numeros <contextual|digitos|verbatim>
                  --emojis <omitir|interpretar>
                  --voz <nombre>      Selecciona la voz (persiste entre comandos)
                  --velocidad <n>     Velocidad (persiste entre comandos)
                  --volumen <n>       Volumen (persiste entre comandos)
                  --guardar <ruta>    Guarda el texto hablado en un archivo
                  --lenguaje <id>     Fuerza el lenguaje de programación (p. ej. python, csharp)

            Códigos de salida:
              0  comando completado (incluida la ayuda y la salida normal)
              1  error de uso (comando desconocido o argumento faltante) o error no controlado

            Ejemplos:
              Lector leer "Hola, 123 worlds 😀"
              Lector preparar "El precio es 25,50 €"
              Lector archivo ejemplo.cs --sin-hablar
              Lector --voz "Elvira" --velocidad 1.2 leer "Buenos días"
            """);
    }
}
