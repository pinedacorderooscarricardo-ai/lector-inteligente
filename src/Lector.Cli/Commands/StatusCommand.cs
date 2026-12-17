namespace Lector.Cli.Commands;

/// <summary>Muestra el estado del reproductor.</summary>
public sealed class StatusCommand : CliCommand
{
    public StatusCommand()
        : base("estado", "estado", "Muestra el estado del reproductor", "status")
    {
    }

    public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Playback.ShowStatus();
        return Task.FromResult(CliCommandOutcome.Success);
    }
}
