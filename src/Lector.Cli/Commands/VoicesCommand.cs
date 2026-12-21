namespace Lector.Cli.Commands;

/// <summary>Lista las voces instaladas del catálogo.</summary>
public sealed class VoicesCommand : CliCommand
{
    public VoicesCommand()
        : base("voces", "voces", "Lista las voces SAPI instaladas (sin conexión)", "voices")
    {
    }

    public override async Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Playback.IsActive)
        {
            context.Errors.ShowOptionError(
                "Hay una lectura en curso: usa 'detener' antes de listar las voces.");
            return CliCommandOutcome.Failure;
        }

        await context.Voices.ListAsync(context.State).ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
