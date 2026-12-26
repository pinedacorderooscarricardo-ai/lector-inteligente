namespace Lector.Cli.Commands;

/// <summary>Procesa un texto con el motor lingüístico y lo lee en voz alta.</summary>
public sealed class ReadCommand : CliCommand
{
    public ReadCommand()
        : base("leer", "leer <texto>",
            "Procesa el texto con el motor lingüístico y lo lee en voz alta", "read")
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

        var result = await context.Reading.ReadTextAsync(string.Join(' ', arguments), context.State,
            context.Interactive).ConfigureAwait(false);
        return result is { IsTimedOut: true }
            ? CliCommandOutcome.Failure
            : CliCommandOutcome.Success;
    }
}
