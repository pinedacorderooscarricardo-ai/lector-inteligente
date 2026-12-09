using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Cli;

/// <summary>
/// Parseo de la línea de comandos sin efectos secundarios: se puede probar sin
/// inicializar SAPI ni abrir la consola. La selección de voz pendiente la aplica
/// <c>Program</c> después de interpretar las opciones.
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

            if (c is '"' or '\'')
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
        Action<string>? reportError = null)
    {
        var rest = new List<string>();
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
                    if (Next(args, ref i, out var codeMode, reportError))
                        state.CodeMode = codeMode.ToLowerInvariant() switch
                        {
                            "explicacion" or "explanation" => CodeReadingMode.Explanation,
                            "tecnico" or "technical" => CodeReadingMode.TechnicalFallback,
                            _ => Invalid(reportError, "--modo-codigo", codeMode, CodeReadingMode.Natural)
                        };
                    break;
                case "--cultura":
                    if (Next(args, ref i, out var culture, reportError))
                    {
                        if (culture.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            state.Culture = ProcessingCulture.English;
                        else if (culture.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                            state.Culture = ProcessingCulture.Spanish;
                        else
                            state.Culture = Invalid(reportError, "--cultura", culture, ProcessingCulture.Spanish);
                    }
                    break;
                case "--simbolos":
                    if (Next(args, ref i, out var symbols, reportError))
                        state.SymbolMode = symbols.ToLowerInvariant() switch
                        {
                            "omitir" or "omit" => SymbolMode.Omit,
                            "literal" => SymbolMode.Literal,
                            "verbatim" => SymbolMode.Verbatim,
                            "interpretar" or "interpret" => SymbolMode.Interpret,
                            _ => Invalid(reportError, "--simbolos", symbols, SymbolMode.Interpret)
                        };
                    break;
                case "--numeros":
                    if (Next(args, ref i, out var numbers, reportError))
                        state.NumberMode = numbers.ToLowerInvariant() switch
                        {
                            "digitos" or "digits" => NumberMode.Digits,
                            "verbatim" => NumberMode.Verbatim,
                            "contextual" => NumberMode.Contextual,
                            _ => Invalid(reportError, "--numeros", numbers, NumberMode.Contextual)
                        };
                    break;
                case "--emojis":
                    if (Next(args, ref i, out var emojis, reportError))
                    {
                        state.EmojiMode = emojis.Equals("omitir", StringComparison.OrdinalIgnoreCase) ||
                                          emojis.Equals("omit", StringComparison.OrdinalIgnoreCase)
                            ? EmojiMode.Omit
                            : emojis.Equals("interpretar", StringComparison.OrdinalIgnoreCase) ||
                              emojis.Equals("interpret", StringComparison.OrdinalIgnoreCase)
                                ? EmojiMode.Interpret
                                : Invalid(reportError, "--emojis", emojis, EmojiMode.Interpret);
                    }
                    break;
                case "--voz":
                    if (Next(args, ref i, out var voice, reportError))
                        state.PendingVoice = voice;
                    break;
                case "--velocidad":
                    if (Next(args, ref i, out var speed, reportError))
                    {
                        if (double.TryParse(speed, NumberStyles.Float, CultureInfo.InvariantCulture,
                                out var parsedRate) && parsedRate is >= 0.5 and <= 2.0)
                            state.Rate = parsedRate;
                        else
                            Invalid(reportError, "--velocidad", speed, 1.0);
                    }
                    break;
                case "--volumen":
                    if (Next(args, ref i, out var vol, reportError))
                    {
                        if (int.TryParse(vol, NumberStyles.Integer, CultureInfo.InvariantCulture,
                                out var parsedVolume) && parsedVolume is >= 0 and <= 100)
                            state.Volume = parsedVolume / 100.0;
                        else
                            Invalid(reportError, "--volumen", vol, 1.0);
                    }
                    break;
                case "--guardar":
                    if (Next(args, ref i, out var savePath, reportError))
                        state.SavePath = savePath;
                    break;
                case "--lenguaje":
                case "--language":
                    if (Next(args, ref i, out var language, reportError))
                        state.Language = language;
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }
        return rest;
    }

    /// <summary>Avisa del valor descartado y devuelve el valor por defecto.</summary>
    private static T Invalid<T>(Action<string>? reportError, string option, string value, T fallback)
    {
        reportError?.Invoke($"Valor no válido '{value}' para '{option}'. Se usa el valor por defecto.");
        return fallback;
    }

    private static bool Next(string[] args, ref int index, out string value,
        Action<string>? reportError)
    {
        if (index + 1 < args.Length && !KnownOptions.Contains(args[index + 1]))
        {
            value = args[++index];
            return true;
        }
        // El token siguiente es otra opción: no se consume como valor, para que
        // '--voz --codigo' no convierta '--codigo' en un nombre de voz.
        value = string.Empty;
        reportError?.Invoke($"Falta el valor de la opción '{args[index]}'.");
        return false;
    }
}
