using Lector.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Lector.App.Platform;

/// <summary>
/// Adaptador del puerto de diagnóstico del núcleo al `ILogger` de MAUI y, de
/// forma opcional, a un archivo local privado y acotado. Si no hay factoría de
/// log ni archivo activado, descarta en silencio.
/// </summary>
internal sealed class MauiDiagnosticsSink : IDiagnosticsSink
{
    private readonly ILoggerFactory? _factory;
    private readonly IDiagnosticsSink? _local;

    public MauiDiagnosticsSink(ILoggerFactory? factory, IDiagnosticsSink? local = null)
    {
        _factory = factory;
        _local = local;
    }

    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
        if (_factory is not null)
        {
            var mauiLevel = level switch
            {
                DiagnosticLevel.Debug => LogLevel.Debug,
                DiagnosticLevel.Information => LogLevel.Information,
                DiagnosticLevel.Warning => LogLevel.Warning,
                _ => LogLevel.Error
            };
            _factory.CreateLogger(category).Log(mauiLevel, exception, "{Message}", message);
        }
        if (_local is not null)
        {
            try
            {
                _local.Log(level, category, message, exception);
            }
            catch (Exception)
            {
                // Un destino local defectuoso no puede romper la operación.
            }
        }
    }
}
