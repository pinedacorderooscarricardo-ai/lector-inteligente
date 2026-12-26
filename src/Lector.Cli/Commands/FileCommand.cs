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

        // Los argumentos se unen como en 'leer': una ruta sin comillas con
        // espacios no debe truncarse al primer token.
        var path = string.Join(' ', arguments);

        // --guardar escribe con reemplazo atómico: si apunta al propio documento
        // importado, lo destruiría. Se rechaza antes de leer y de guardar.
        if (!string.IsNullOrWhiteSpace(context.State.SavePath) &&
            IsSamePath(context.State.SavePath, path))
        {
            context.Errors.ShowOptionError(
                "--guardar no puede sobrescribir el documento que se está leyendo.");
            return CliCommandOutcome.Failure;
        }

        var result = await context.Reading.ReadFileAsync(path, context.State, context.Interactive)
            .ConfigureAwait(false);
        return result is { IsTimedOut: true }
            ? CliCommandOutcome.Failure
            : CliCommandOutcome.Success;
    }

    private static bool IsSamePath(string first, string second)
    {
        try
        {
            return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            // Una ruta inválida no es una colisión demostrable: que el error real
            // (de lectura o de escritura) se reporte con su propio mensaje.
            return false;
        }
    }
}
