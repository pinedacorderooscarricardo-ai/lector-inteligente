using System.Text;
using Lector.Cli.Configuration;
using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Cli;

/// <summary>
/// Parseo de la línea de comandos sin dependencias de consola ni del motor:
/// aplica las opciones sobre el <see cref="CliState"/> del comando en curso y
/// devuelve los tokens restantes, de modo que se puede probar sin SAPI. La
/// selección de voz pendiente la aplica <see cref="CliApplication"/> después
/// de interpretar las opciones.
/// </summary>
public static class CliCommandLine
{
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "-n", "--sin-hablar", "--hablar", "--codigo", "--texto", "--modo-codigo",
        "--cultura", "--simbolos", "--numeros", "--emojis", "--voz", "--velocidad",
        "--volumen", "--guardar", "--lenguaje", "--language"
    };

    /// <summary>
    /// Quita solo las comillas que envuelven el token completo. Una comilla sin
    /// cerrar agrupa el resto de la línea en un único token; el regex anterior
    /// caía a \S+ y partía la frase en dos tokens.
    /// </summary>
    public static List<string> SplitCommandLine(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var started = false;

        foreach (var c in line)
        {
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else
                    current.Append(c);
                continue;
            }

            // Solo se reconoce una comilla al empezar un token: en Windows la
            // comilla simple no es un delimitador del shell y aparece de forma
            // legítima dentro de rutas y nombres (O'Brien, don't.txt). Tratarla
            // como apertura a mitad de token borraba ese carácter y fusionaba
            // el resto de la línea en un único token.
            if (!started && c is '"' or '\'')
            {
                quote = c;
                started = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (started && current.Length > 0)
                    tokens.Add(current.ToString());
                current.Clear();
                started = false;
                continue;
            }

            current.Append(c);
            started = true;
        }

        if (started && current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    public static List<string> ParseOptions(string[] args, CliState state,
        Action<string>? reportError = null) =>
        ParseOptions(args, state, reportError, out _);

    /// <summary>
    /// Igual que la sobrecarga anterior pero informando cuántos errores de uso se
    /// notificaron: el despachador distingue «no hay comando» de «no hay comando
    /// porque la línea era incorrecta» para devolver el código de salida adecuado.
    /// </summary>
    public static List<string> ParseOptions(string[] args, CliState state,
        Action<string>? reportError, out int errorCount)
    {
        var rest = new List<string>();
        var errors = 0;
        void Report(string message)
        {
            errors++;
            reportError?.Invoke(message);
        }

        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i].ToLowerInvariant();
            switch (option)
            {
                case "-n": case "--sin-hablar": state.Speak = false; break;
                case "--hablar": state.Speak = true; break;
                case "--codigo": state.ForceCode = true; state.ForceText = false; break;
                case "--texto": state.ForceText = true; state.ForceCode = false; break;
                case "--modo-codigo":
                    if (Next(args, ref i, out var codeMode, Report))
                        state.CodeMode = codeMode.ToLowerInvariant() switch
                        {
                            "explicacion" or "explanation" => CodeReadingMode.Explanation,
                            "tecnico" or "technical" => CodeReadingMode.TechnicalFallback,
                            _ => Invalid(Report, "--modo-codigo", codeMode, CodeReadingMode.Natural)
                        };
                    break;
                case "--cultura":
                    if (Next(args, ref i, out var culture, Report))
                    {
                        if (culture.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            state.Culture = ProcessingCulture.English;
                        else if (culture.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                            state.Culture = ProcessingCulture.Spanish;
                        else
                            state.Culture = Invalid(Report, "--cultura", culture, ProcessingCulture.Spanish);
                    }
                    break;
                case "--simbolos":
                    if (Next(args, ref i, out var symbols, Report))
                        state.SymbolMode = symbols.ToLowerInvariant() switch
                        {
                            "omitir" or "omit" => SymbolMode.Omit,
                            "literal" => SymbolMode.Literal,
                            "verbatim" => SymbolMode.Verbatim,
                            "interpretar" or "interpret" => SymbolMode.Interpret,
                            _ => Invalid(Report, "--simbolos", symbols, SymbolMode.Interpret)
                        };
                    break;
                case "--numeros":
                    if (Next(args, ref i, out var numbers, Report))
                        state.NumberMode = numbers.ToLowerInvariant() switch
                        {
                            "digitos" or "digits" => NumberMode.Digits,
                            "verbatim" => NumberMode.Verbatim,
                            "contextual" => NumberMode.Contextual,
                            _ => Invalid(Report, "--numeros", numbers, NumberMode.Contextual)
                        };
                    break;
                case "--emojis":
                    if (Next(args, ref i, out var emojis, Report))
                    {
                        state.EmojiMode = emojis.Equals("omitir", StringComparison.OrdinalIgnoreCase) ||
                                          emojis.Equals("omit", StringComparison.OrdinalIgnoreCase)
                            ? EmojiMode.Omit
                            : emojis.Equals("interpretar", StringComparison.OrdinalIgnoreCase) ||
                              emojis.Equals("interpret", StringComparison.OrdinalIgnoreCase)
                                ? EmojiMode.Interpret
                                : Invalid(Report, "--emojis", emojis, EmojiMode.Interpret);
                    }
                    break;
                case "--voz":
                    if (Next(args, ref i, out var voice, Report))
                        state.PendingVoice = voice;
                    break;
                case "--velocidad":
                    if (Next(args, ref i, out var speed, Report))
                    {
                        if (CliOptionValidator.TryParseRate(speed, out var parsedRate))
                            state.Rate = parsedRate;
                        else
                            state.Rate = Invalid(Report, "--velocidad", speed, 1.0);
                    }
                    break;
                case "--volumen":
                    if (Next(args, ref i, out var vol, Report))
                    {
                        if (CliOptionValidator.TryParseVolume(vol, out var parsedVolume))
                            state.Volume = parsedVolume / 100.0;
                        else
                            state.Volume = Invalid(Report, "--volumen", vol, 1.0);
                    }
                    break;
                case "--guardar":
                    if (Next(args, ref i, out var savePath, Report))
                        state.SavePath = savePath;
                    break;
                case "--lenguaje":
                case "--language":
                    if (Next(args, ref i, out var language, Report))
                        state.Language = language;
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }

        errorCount = errors;
        return rest;
    }

    /// <summary>Avisa del valor descartado y devuelve el valor por defecto.</summary>
    private static T Invalid<T>(Action<string>? reportError, string option, string value, T fallback)
    {
        reportError?.Invoke($"Valor no válido '{value}' para '{option}'. Se usa el valor por defecto.");
        return fallback;
    }

    private static bool Next(string[] args, ref int index, out string value,
        Action<string> reportError)
    {
        if (index + 1 < args.Length && !KnownOptions.Contains(args[index + 1]))
        {
            var option = args[index];
            value = args[++index];
            // Un valor vacío no es un valor: '--guardar ""' no debe ignorarse en
            // silencio y '--voz ""' no debe dejar la voz anterior sin aviso.
            if (!string.IsNullOrWhiteSpace(value))
                return true;
            reportError($"La opción '{option}' necesita un valor no vacío.");
            return false;
        }
        // El token siguiente es otra opción: no se consume como valor, para que
        // '--voz --codigo' no convierta '--codigo' en un nombre de voz.
        value = string.Empty;
        reportError($"Falta el valor de la opción '{args[index]}'.");
        return false;
    }
}
