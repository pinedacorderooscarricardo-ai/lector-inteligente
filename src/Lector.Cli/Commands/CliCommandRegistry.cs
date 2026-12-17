using System.Diagnostics.CodeAnalysis;

namespace Lector.Cli.Commands;

/// <summary>
/// Registro de comandos por nombre y alias. Resolver un comando no depende de un
/// switch central: añadir uno nuevo es registrarlo, y la ayuda se genera del
/// mismo registro.
/// </summary>
public sealed class CliCommandRegistry
{
    private readonly Dictionary<string, CliCommand> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CliCommand> _commands = new();

    public CliCommandRegistry(IEnumerable<CliCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        foreach (var command in commands)
        {
            ArgumentNullException.ThrowIfNull(command);
            _commands.Add(command);
            foreach (var name in command.AllNames)
            {
                if (!_byName.TryAdd(name, command))
                    throw new InvalidOperationException(
                        $"El comando o alias '{name}' ya está registrado.");
            }
        }
    }

    /// <summary>Comandos en orden de registro (el que usa la ayuda).</summary>
    public IReadOnlyList<CliCommand> Commands => _commands;

    /// <summary>Comando para un nombre o alias, o <c>null</c> si no existe.</summary>
    public CliCommand? Resolve(string name) =>
        _byName.TryGetValue(name, out var command) ? command : null;

    public bool TryResolve(string name, [NotNullWhen(true)] out CliCommand? command) =>
        _byName.TryGetValue(name, out command);

    /// <summary>Registro de la CLI real con todos sus comandos.</summary>
    public static CliCommandRegistry CreateDefault() => new(new CliCommand[]
    {
        new ReadCommand(),
        new PrepareCommand(),
        new FileCommand(),
        new VoicesCommand(),
        new VoiceCommand(),
        new RateCommand(),
        new VolumeCommand(),
        new PauseCommand(),
        new ResumeCommand(),
        new StopCommand(),
        new StatusCommand(),
        new HelpCommand(),
        new ExitCommand()
    });
}
