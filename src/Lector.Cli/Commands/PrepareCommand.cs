namespace Lector.Cli.Commands;

/// <summary>Muestra el texto hablado sin reproducir audio.</summary>
public sealed class PrepareCommand : CliCommand
{
    public PrepareCommand()
        : base("preparar", "preparar <texto>", "Muestra el texto hablado sin reproducir audio",
            "prepare")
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

        // Solo este comando silencia la lectura; el estado se restaura siempre,
        // aunque el procesamiento o la escritura del archivo fallen.
        var speak = context.State.Speak;
        context.State.Speak = false;
        try
        {
            await context.Reading.ReadTextAsync(string.Join(' ', arguments), context.State,
                context.Interactive).ConfigureAwait(false);
        }
        finally
        {
            context.State.Speak = speak;
        }
        return CliCommandOutcome.Success;
    }
}
