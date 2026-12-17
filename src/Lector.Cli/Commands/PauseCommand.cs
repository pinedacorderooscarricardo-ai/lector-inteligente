namespace Lector.Cli.Commands;

/// <summary>Pausa la lectura en curso.</summary>
public sealed class PauseCommand : CliCommand
{
    public PauseCommand()
        : base("pausa", "pausa", "Pausa la lectura en curso", "pause")
    {
    }

    public override async Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Playback.PauseAsync().ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
