namespace Lector.Cli.Commands;

/// <summary>Muestra la ayuda generada del registro de comandos.</summary>
public sealed class HelpCommand : CliCommand
{
    public HelpCommand()
        : base("ayuda", "ayuda", "Muestra esta ayuda", "help", "-h", "--help")
    {
    }

    public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Help.Print(context.Commands.Commands);
        return Task.FromResult(CliCommandOutcome.Success);
    }
}
