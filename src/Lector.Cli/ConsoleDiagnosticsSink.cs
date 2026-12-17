using Lector.Core.Abstractions;

namespace Lector.Cli;

/// <summary>Destino de diagnóstico de la consola: nivel, categoría y excepción en `stderr`.</summary>
internal sealed class ConsoleDiagnosticsSink : IDiagnosticsSink
{
    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
        Console.Error.WriteLine($"[{level}] {category}: {message}");
        if (exception is not null)
            Console.Error.WriteLine(exception);
    }
}
