using System.Globalization;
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
        "--volumen", "--guardar"
    };

    /// <summary>Quita solo las comillas que envuelven el token completo.</summary>
    public static List<string> SplitCommandLine(string line) =>
        Regex.Matches(line, "\"[^\"]*\"|'[^']*'|\\S+")
            .Select(m => m.Value.Length >= 2 &&
                         (m.Value[0] == '"' || m.Value[0] == '\'') &&
                         m.Value[^1] == m.Value[0]
                ? m.Value[1..^1]
                : m.Value)
            .Where(s => s.Length > 0)
            .ToList();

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
                case "--codigo": state.ForceCode = true; break;
                case "--texto": state.ForceCode = false; break;
                case "--modo-codigo":
                    if (Next(args, ref i, out var codeMode, reportError))
                        state.CodeMode = codeMode.ToLowerInvariant() switch
                        {
                            "explicacion" or "explanation" => CodeReadingMode.Explanation,
                            "tecnico" or "technical" => CodeReadingMode.TechnicalFallback,
                            _ => CodeReadingMode.Natural
                        };
                    break;
                case "--cultura":
                    if (Next(args, ref i, out var culture, reportError))
                        state.Culture = culture.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                            ? ProcessingCulture.English : ProcessingCulture.Spanish;
                    break;
                case "--simbolos":
                    if (Next(args, ref i, out var symbols, reportError))
                        state.SymbolMode = symbols.ToLowerInvariant() switch
                        {
                            "omitir" or "omit" => SymbolMode.Omit,
                            "literal" => SymbolMode.Literal,
                            "verbatim" => SymbolMode.Verbatim,
                            _ => SymbolMode.Interpret
                        };
                    break;
                case "--numeros":
                    if (Next(args, ref i, out var numbers, reportError))
                        state.NumberMode = numbers.ToLowerInvariant() switch
                        {
                            "digitos" or "digits" => NumberMode.Digits,
                            "verbatim" => NumberMode.Verbatim,
                            _ => NumberMode.Contextual
                        };
                    break;
                case "--emojis":
                    if (Next(args, ref i, out var emojis, reportError))
                        state.EmojiMode = emojis.Equals("omitir", StringComparison.OrdinalIgnoreCase) ||
                                          emojis.Equals("omit", StringComparison.OrdinalIgnoreCase)
                            ? EmojiMode.Omit : EmojiMode.Interpret;
                    break;
                case "--voz":
                    if (Next(args, ref i, out var voice, reportError))
                        state.PendingVoice = voice;
                    break;
                case "--velocidad":
                    if (Next(args, ref i, out var speed, reportError) &&
                        double.TryParse(speed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedRate) &&
                        parsedRate is >= 0.5 and <= 2.0)
                        state.Rate = parsedRate;
                    break;
                case "--volumen":
                    if (Next(args, ref i, out var vol, reportError) &&
                        int.TryParse(vol, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVolume) &&
                        parsedVolume is >= 0 and <= 100)
                        state.Volume = parsedVolume / 100.0;
                    break;
                case "--guardar":
                    if (Next(args, ref i, out var savePath, reportError))
                        state.SavePath = savePath;
                    break;
                default:
                    rest.Add(args[i]);
                    break;
            }
        }
        return rest;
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
