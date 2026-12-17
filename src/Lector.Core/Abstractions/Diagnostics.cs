namespace Lector.Core.Abstractions;

/// <summary>Nivel de un mensaje de diagnóstico.</summary>
public enum DiagnosticLevel
{
    Debug,
    Information,
    Warning,
    Error
}

/// <summary>
/// Destino de los mensajes de diagnóstico del núcleo y la infraestructura
/// (errores de motores, verificaciones, descartes de persistencia). Es un puerto
/// propio —sin paquetes de logging en esta capa—: cada host lo adapta a su
/// infraestructura (`ILogger` en la app MAUI, consola en la CLI) y las pruebas lo
/// sustituyen por un registro en memoria. Las implementaciones no deben lanzar:
/// aun así, quien emite protege la llamada para que un destino defectuoso no
/// rompa la operación en curso. Nunca deben incluir el texto del usuario.
/// </summary>
public interface IDiagnosticsSink
{
    void Log(DiagnosticLevel level, string category, string message, Exception? exception = null);
}

/// <summary>Destino nulo por defecto: descarta todo sin coste de registro.</summary>
public sealed class NullDiagnosticsSink : IDiagnosticsSink
{
    public static readonly NullDiagnosticsSink Instance = new();

    private NullDiagnosticsSink()
    {
    }

    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
    }
}
