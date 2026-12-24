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

        // InvalidDataException/NotSupportedException también las lanzan
        // componentes ajenos (descompresores, códecs, plataforma) con detalles
        // internos. Solo se conserva el mensaje si lo escribió Lector.
        if (ex is InvalidDataException or NotSupportedException)
        {
            if (IsAuthoredByLector(ex))
                return ex.Message;

            Trace.WriteLine(
                $"[lector] Mensaje ajeno de {ex.GetType().Name} redactado: {ex.Message}");
            return ex is InvalidDataException
                ? "El archivo no tiene un formato válido."
                : "La operación solicitada no está disponible.";
        }

        return ex switch
        {
            FileNotFoundException => "No se encontró el archivo.",
            DirectoryNotFoundException => "No se encontró la carpeta.",
            UnauthorizedAccessException => "No hay permisos para acceder al archivo.",
            OperationCanceledException => "Operación cancelada.",
            IOException => "No se pudo acceder al archivo.",
            ArgumentException => "El valor indicado no es válido.",
            // El mensaje explica qué hacer (detener la lectura); es estable y
            // forma parte del contrato con la interfaz y la consola.
            SpeechEngineBusyException busy => busy.Message,
            // La pantalla de recuperación del almacén necesita distinguir este
            // caso de un fallo interno; el mensaje es estable y accionable.
            StorageKeyMismatchException mismatch => mismatch.Message,
            InvalidOperationException => "La operación no se pudo completar.",
            _ => "Se produjo un error inesperado."
        };
    }

    /// <summary>
    /// Indica si el mensaje lo escribió código propio. Se deduce del ensamblado
    /// donde se lanzó: los validadores viven en Lector.*. Sin traza (excepción
    /// creada pero no lanzada, p. ej. en pruebas, o serializada) no hay origen
    /// que consultar y se conserva el mensaje para no romper el contrato previo.
    /// Tampoco se redacta un relanzamiento del runtime (await de una tarea
    /// fallida): ahí no hay origen real que juzgar. Con un origen ajeno
    /// identificable (descompresor, códec, plataforma) se redacta siempre.
    /// </summary>
    private static bool IsAuthoredByLector(Exception ex)
    {
        var site = ex.TargetSite;
        if (site is null)
            return true;

        var assembly = site.DeclaringType?.Assembly;
        var name = assembly?.GetName().Name ?? string.Empty;
        if (name.StartsWith("Lector", StringComparison.Ordinal))
            return true;

        return site.DeclaringType?.FullName is
            "System.Runtime.ExceptionServices.ExceptionDispatchInfo" or
            "System.Runtime.CompilerServices.TaskAwaiter";
    }
}
