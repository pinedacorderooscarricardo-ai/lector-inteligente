using System.Diagnostics;

namespace Lector.Shared.Errors;

/// <summary>
/// Convierte excepciones en mensajes estables para la CLI y la interfaz. Las
/// rutas absolutas y los detalles internos (SQLite, SAPI, WinRT) se envían solo
/// al log local; nunca se muestran al usuario.
/// </summary>
public static class UserFacingErrors
{
    /// <summary>
    /// Excepciones con mensaje redactado por nuestro código: no contienen datos
    /// del equipo y son útiles para el usuario (límite de tamaño, formato, etc.).
    /// </summary>
    public static string Describe(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        Trace.WriteLine($"[lector] {ex}");

        if (ex is InvalidDataException or NotSupportedException)
            return ex.Message;

        return ex switch
        {
            FileNotFoundException => "No se encontró el archivo.",
            DirectoryNotFoundException => "No se encontró la carpeta.",
            UnauthorizedAccessException => "No hay permisos para acceder al archivo.",
            OperationCanceledException => "Operación cancelada.",
            IOException => "No se pudo acceder al archivo.",
            ArgumentException => "El valor indicado no es válido.",
            InvalidOperationException => "La operación no se pudo completar.",
            _ => "Se produjo un error inesperado."
        };
    }
}
