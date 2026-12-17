using Lector.Cli.Presentation;
using Lector.Cli.Services;

namespace Lector.Cli.Commands;

/// <summary>
/// Todo lo que un comando puede usar en una ejecución concreta: el estado del
/// comando en curso, la consola, el presentador de errores y los servicios.
/// Se crea una instancia por comando; no comparte estado mutable entre comandos
/// salvo el propio <see cref="CliState"/>, que es del despacho.
/// </summary>
public sealed class CliCommandContext
{
    public required CliState State { get; init; }

    public required ICliConsole Console { get; init; }

    public required CliErrorPresenter Errors { get; init; }

    public required CliReadingService Reading { get; init; }

    public required CliPlaybackService Playback { get; init; }

    public required CliVoiceService Voices { get; init; }

    public required CliCommandRegistry Commands { get; init; }

    public required CliHelpPrinter Help { get; init; }

    /// <summary>Modo interactivo: la reproducción puede seguir en segundo plano.</summary>
    public required bool Interactive { get; init; }
}
