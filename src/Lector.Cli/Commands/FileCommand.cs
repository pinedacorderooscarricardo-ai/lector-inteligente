namespace Lector.Cli.Commands;

/// <summary>Importa un documento y lo entrega al flujo de lectura.</summary>
public sealed class FileCommand : CliCommand
{
    public FileCommand()
        : base("archivo", "archivo <ruta>",
            "Importa un documento (TXT/MD/código/PDF/DOCX/EPUB/RTF) y lo lee",
            "importar", "file")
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

        await context.Reading.ReadFileAsync(arguments[0], context.State, context.Interactive)
            .ConfigureAwait(false);
        return CliCommandOutcome.Success;
    }
}
