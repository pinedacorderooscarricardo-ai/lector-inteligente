namespace Lector.Cli.Commands;

/// <summary>Selecciona la voz activa por nombre, id o cultura.</summary>
public sealed class VoiceCommand : CliCommand
{
    public VoiceCommand()
        : base("voz", "voz <nombre>", "Selecciona una voz por nombre o idioma", "voice")
    {
    }

    public override async Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count == 0)
        {
            context.Errors.ShowUsage(Usage);
            return CliCommandOutcome.Failure;
        }

        await context.Voices.SelectAsync(context.State, string.Join(' ', arguments))
            .ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
