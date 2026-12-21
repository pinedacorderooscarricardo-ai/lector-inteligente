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

        if (context.Playback.IsActive)
        {
            context.Errors.ShowOptionError(
                "Hay una lectura en curso: usa 'detener' antes de cambiar de voz.");
            return CliCommandOutcome.Failure;
        }

        return await context.Voices.SelectAsync(context.State, string.Join(' ', arguments))
            .ConfigureAwait(false)
            ? CliCommandOutcome.Success
            : CliCommandOutcome.Failure;
    }
}
