using Lector.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Lector.App.Platform;

/// <summary>
/// Adaptador del puerto de diagnóstico del núcleo al `ILogger` de MAUI: los
/// mensajes acaban en el destino que el host tenga configurado (salida de
/// depuración en DEBUG). Si no hay factoría registrada, descarta en silencio.
/// </summary>
internal sealed class MauiDiagnosticsSink : IDiagnosticsSink
{
    private readonly ILoggerFactory? _factory;

    public MauiDiagnosticsSink(ILoggerFactory? factory) => _factory = factory;

    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
        if (_factory is null)
            return;
        var mauiLevel = level switch
        {
            DiagnosticLevel.Debug => LogLevel.Debug,
            DiagnosticLevel.Information => LogLevel.Information,
            DiagnosticLevel.Warning => LogLevel.Warning,
            _ => LogLevel.Error
        };
        _factory.CreateLogger(category).Log(mauiLevel, exception, "{Message}", message);
    }
}
