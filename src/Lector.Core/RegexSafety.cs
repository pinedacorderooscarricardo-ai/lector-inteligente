using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Lector.Core;

/// <summary>
/// Límites de ejecución para expresiones regulares aplicadas a texto no confiable.
/// Un patrón con retroceso catastrófico (ReDoS) debe agotar el tiempo y devolver un
/// resultado seguro; nunca bloquear el hilo indefinidamente.
/// </summary>
public static class RegexSafety
{
    /// <summary>
    /// Tiempo máximo por coincidencia: holgado para texto normal y corto frente a
    /// una entrada adversaria. Es una constante para poder usarse en atributos
    /// <see cref="GeneratedRegexAttribute"/>.
    /// </summary>
    public const int TimeoutMilliseconds = 2000;

    /// <summary>Mismo límite como <see cref="TimeSpan"/> para regex construidos en tiempo de ejecución.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(TimeoutMilliseconds);

    /// <summary><see cref="Regex.IsMatch(string)"/> que trata el agotamiento como ausencia de coincidencia.</summary>
    public static bool IsMatch(Regex regex, string input, string? context = null)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException ex)
        {
            Report(ex, context);
            return false;
        }
    }

    /// <summary>Variante de extensión: <c>Pattern().IsMatchSafe(texto)</c>.</summary>
    public static bool IsMatchSafe(this Regex regex, string input, string? context = null) =>
        IsMatch(regex, input, context);

    /// <summary><see cref="Regex.Match(string)"/> que trata el agotamiento como ausencia de coincidencia.</summary>
    public static Match? Match(Regex regex, string input, string? context = null)
    {
        try
        {
            return regex.Match(input);
        }
        catch (RegexMatchTimeoutException ex)
        {
            Report(ex, context);
            return null;
        }
    }

    /// <summary>Variante de extensión: <c>Pattern().MatchSafe(texto)</c>.</summary>
    public static Match? MatchSafe(this Regex regex, string input, string? context = null) =>
        Match(regex, input, context);

    /// <summary>
    /// Registra el detalle solo en el log local: el patrón y el texto no deben
    /// llegar al usuario.
    /// </summary>
    public static void Report(RegexMatchTimeoutException ex, string? context = null) =>
        Trace.WriteLine(
            $"[lector] Regex agotó el tiempo ({context ?? "sin contexto"}): patrón='{ex.Pattern}', " +
            $"entrada={ex.Input?.Length ?? 0} caracteres.");
}
