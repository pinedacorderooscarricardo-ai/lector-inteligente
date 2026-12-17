namespace Lector.Cli.Commands;

/// <summary>
/// Salida normal del programa. En modo interactivo el bucle la intercepta antes
/// de despachar (también 'q'), porque debe detener la reproducción en curso;
/// fuera del bucle simplemente termina con éxito, como antes.
/// </summary>
public sealed class ExitCommand : CliCommand
{
    public ExitCommand()
        : base("salir", "salir", "Termina el programa (en modo interactivo)", "exit")
    {
    }

    public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments) => Task.FromResult(CliCommandOutcome.Success);
}
