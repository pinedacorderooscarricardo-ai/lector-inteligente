namespace Lector.Cli.Commands;

/// <summary>Resultado de un comando; se traduce al código de salida 0/1 de la CLI.</summary>
public enum CliCommandOutcome
{
    Success,
    Failure
}

/// <summary>
/// Un comando de la consola con su metadata para el registro y la ayuda.
/// Los comandos solo orquestan: delegan en los servicios y no hablan con el
/// motor de audio ni formatean errores por su cuenta.
/// </summary>
public abstract class CliCommand
{
    protected CliCommand(string name, string usage, string summary, params string[] aliases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(usage);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(aliases);

        Name = name;
        Usage = usage;
        Summary = summary;
        Aliases = aliases;
    }

    /// <summary>Nombre canónico del comando.</summary>
    public string Name { get; }

    /// <summary>Alias aceptados (incluye variantes en inglés y atajos).</summary>
    public IReadOnlyList<string> Aliases { get; }

    /// <summary>Línea de uso que aparece en la ayuda y en los errores de argumentos.</summary>
    public string Usage { get; }

    /// <summary>Descripción breve para la ayuda automática.</summary>
    public string Summary { get; }

    /// <summary>Todos los nombres que resuelven a este comando.</summary>
    public IEnumerable<string> AllNames => new[] { Name }.Concat(Aliases);

    public abstract Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments);
}
