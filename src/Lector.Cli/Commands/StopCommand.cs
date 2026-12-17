namespace Lector.Cli.Commands;

/// <summary>Detiene la lectura en curso.</summary>
public sealed class StopCommand : CliCommand
{
    public StopCommand()
        : base("detener", "detener", "Detiene la reproducción", "stop")
    {
    }

    public override async Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Playback.StopAsync().ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
