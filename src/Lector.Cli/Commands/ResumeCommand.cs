namespace Lector.Cli.Commands;

/// <summary>Reanuda la lectura pausada.</summary>
public sealed class ResumeCommand : CliCommand
{
    public ResumeCommand()
        : base("reanudar", "reanudar", "Reanuda la lectura en pausa", "resume")
    {
    }

    public override async Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Playback.ResumeAsync().ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
