using Lector.Core.Abstractions;
using Lector.Infrastructure.Diagnostics;

namespace Lector.Cli;

/// <summary>
/// Destino de diagnóstico de la consola. Por defecto escribe una línea breve en
/// `stderr` con rutas y secretos redactados y solo el tipo de la excepción; el
/// detalle técnico completo solo se añade si se habilita expresamente el modo
/// detallado con <see cref="DetailedEnvironmentVariable"/>.
/// </summary>
internal sealed class ConsoleDiagnosticsSink : IDiagnosticsSink
{
    /// <summary>
    /// Variable de entorno que activa el diagnóstico detallado. Valores
    /// afirmativos explícitos: `1`, `true`, `si`/`sí`, `yes`. Cualquier otro
    /// valor (o su ausencia) mantiene la salida breve.
    /// </summary>
    public const string DetailedEnvironmentVariable = "LECTOR_CLI_DIAGNOSTICO_DETALLADO";

    private readonly bool _detailed;
    private readonly TextWriter? _error;

    public ConsoleDiagnosticsSink(bool detailed = false, TextWriter? error = null)
    {
        _detailed = detailed;
        _error = error;
    }

    public static bool IsDetailedRequested(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var normalized = value.Trim();
        return normalized.Equals("1", StringComparison.Ordinal) ||
               normalized.Equals("true", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("si", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("sí", StringComparison.OrdinalIgnoreCase);
    }

    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
        var error = _error ?? Console.Error;
        var line = $"[{level}] {LocalFileDiagnosticsSink.Redact(category, 80)}: " +
            $"{LocalFileDiagnosticsSink.Redact(message)}";
        if (exception is not null)
            line += $" ({exception.GetType().Name})";
        error.WriteLine(line);

        if (_detailed && exception is not null)
            error.WriteLine(LocalFileDiagnosticsSink.RedactLines(exception.ToString()));
    }
}
