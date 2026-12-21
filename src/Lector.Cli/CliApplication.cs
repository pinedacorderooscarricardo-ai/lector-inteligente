using Lector.Cli.Commands;
using Lector.Cli.Presentation;
using Lector.Cli.Services;

namespace Lector.Cli;

/// <summary>
/// Bucle y despacho de la consola: interpreta las opciones, resuelve el comando
/// en el registro y lo ejecuta. Es la única dueña del estado del comando en
/// curso y de las preferencias que persisten entre comandos; el estado de
/// reproducción procede siempre del motor central.
/// </summary>
public sealed class CliApplication
{
    private readonly ICliConsole _console;
    private readonly CliCommandRegistry _commands;
    private readonly CliReadingService _reading;
    private readonly CliPlaybackService _playback;
    private readonly CliVoiceService _voices;
    private readonly CliErrorPresenter _errors;
    private readonly CliHelpPrinter _help;
    // Preferencias que se conservan entre comandos (voz, velocidad y volumen).
    private readonly CliState _persistentState = new();
    // Estado del comando en curso; se recrea en cada DispatchAsync.
    private CliState _state = new();

    public CliApplication(ICliConsole console, CliCommandRegistry commands,
        CliReadingService reading, CliPlaybackService playback, CliVoiceService voices)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _reading = reading ?? throw new ArgumentNullException(nameof(reading));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _voices = voices ?? throw new ArgumentNullException(nameof(voices));
        _errors = new CliErrorPresenter(console);
        _help = new CliHelpPrinter(console);
    }

    /// <summary>Ejecuta un comando no interactivo y devuelve el código de salida.</summary>
    public async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return await DispatchAsync(args).ConfigureAwait(false)
            ? CliExitCodes.Success
            : CliExitCodes.Failure;
    }

    /// <summary>Bucle interactivo hasta 'salir', 'exit', 'q' o el fin de la entrada.</summary>
    public async Task RunInteractiveAsync()
    {
        _help.PrintBanner();

        while (true)
        {
            _console.Write("Lector> ");
            var line = _console.ReadLine();
            if (line is null)
            {
                await _playback.StopAndWaitAsync().ConfigureAwait(false);
                return;
            }
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var tokens = CliCommandLine.SplitCommandLine(line);
            if (tokens.Count == 0)
                continue;

            var command = tokens[0].ToLowerInvariant();
            if (command is "salir" or "exit" or "q")
            {
                await _playback.StopAndWaitAsync().ConfigureAwait(false);
                return;
            }

            try
            {
                await DispatchAsync(tokens.ToArray(), interactive: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _errors.ShowException(ex);
            }

            // 'salir' puede llegar precedido de opciones ('--sin-hablar salir'):
            // el comando se despacha y marca la salida en el estado del despacho.
            if (_state.ExitRequested)
            {
                await _playback.StopAndWaitAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    /// <summary>
    /// Ejecuta una línea de comando ya tokenizada. Devuelve false cuando el
    /// comando falló por uso incorrecto (código de salida 1). Las excepciones no
    /// se ocultan: se propagan para que el llamador las traduzca.
    /// </summary>
    public async Task<bool> DispatchAsync(string[] args, bool interactive = false)
    {
        ArgumentNullException.ThrowIfNull(args);

        // Cada comando empieza con un estado limpio: solo sobreviven la voz,
        // la velocidad y el volumen; opciones como --codigo o --guardar no se
        // filtran al comando siguiente.
        _state = CliState.From(_persistentState);
        try
        {
            var tokens = CliCommandLine.ParseOptions(args, _state, _errors.ShowOptionError,
                out var optionErrors);
            var voiceFailed = false;
            if (!string.IsNullOrWhiteSpace(_state.PendingVoice))
            {
                // El catálogo espera a que termine la lectura que retiene el
                // sintetizador; desde el prompt eso bloquearía también los
                // comandos 'pausa'/'detener'. Se rechaza el cambio sin esperar.
                if (_playback.IsActive)
                {
                    _errors.ShowOptionError(
                        "Hay una lectura en curso: usa 'detener' antes de cambiar de voz.");
                    voiceFailed = true;
                }
                else
                {
                    voiceFailed = !await _voices.SelectAsync(_state, _state.PendingVoice)
                        .ConfigureAwait(false);
                }
                _state.PendingVoice = null;
            }
            if (tokens.Count == 0)
            {
                _help.Print(_commands.Commands);
                // Sin comando que ejecutar, una línea con opciones incorrectas
                // es un error de uso: el código de salida no puede ser 0.
                return optionErrors == 0 && !voiceFailed;
            }

            var command = _commands.Resolve(tokens[0]);
            if (command is null)
            {
                _errors.ShowUnknownCommand(tokens[0].ToLowerInvariant());
                _help.Print(_commands.Commands);
                return false;
            }

            var context = new CliCommandContext
            {
                State = _state,
                Console = _console,
                Errors = _errors,
                Reading = _reading,
                Playback = _playback,
                Voices = _voices,
                Commands = _commands,
                Help = _help,
                Interactive = interactive
            };
            var outcome = await command.ExecuteAsync(context, tokens.Skip(1).ToArray())
                .ConfigureAwait(false);
            // Una voz pedida y no aplicada es un error de uso aunque el comando
            // restante (p. ej. 'detener') se ejecute igualmente; lo mismo una
            // opción con valor inválido: se descartó y el código de salida debe
            // poder detectarlo (antes solo se miraba si no había comando).
            return outcome == CliCommandOutcome.Success && !voiceFailed && optionErrors == 0;
        }
        finally
        {
            _persistentState.VoiceId = _state.VoiceId;
            _persistentState.Rate = _state.Rate;
            _persistentState.Volume = _state.Volume;
        }
    }
}
