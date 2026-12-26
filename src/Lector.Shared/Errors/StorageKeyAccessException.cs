namespace Lector.Shared.Errors;

/// <summary>
/// Motivo por el que no se pudo obtener o validar la clave del almacén. Solo
/// los datos de clave dañados o que no coinciden con la base son recuperables
/// apartando el almacén; permisos, indisponibilidad temporal y fallos del
/// proveedor seguro nunca deben tratarse como corrupción de la clave.
/// </summary>
public enum StorageKeyFailureKind
{
    MalformedKey,
    KeyMismatch,
    AccessDenied,
    TemporarilyUnavailable,
    ProviderUnavailable
}

/// <summary>
/// Error tipado al obtener la clave del almacén. Conserva la excepción original
/// como <see cref="Exception.InnerException"/> y expone un mensaje estable para
/// la interfaz, sin rutas ni detalles internos del dispositivo.
/// </summary>
public class StorageKeyAccessException : InvalidOperationException
{
    public const string MalformedKeyMessage =
        "La clave del almacén está dañada o tiene un formato no válido.";
    public const string KeyMismatchMessage =
        "La clave del almacén no corresponde a la base de datos cifrada.";
    public const string AccessDeniedMessage =
        "No hay permisos para acceder a la clave o a los datos del almacén.";
    public const string TemporarilyUnavailableMessage =
        "La clave o el almacenamiento del almacén no están disponibles temporalmente.";
    public const string ProviderUnavailableMessage =
        "El almacén seguro de claves del dispositivo no está disponible.";

    public StorageKeyAccessException(StorageKeyFailureKind kind, string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        Kind = kind;
    }

    public StorageKeyFailureKind Kind { get; }

    /// <summary>
    /// Indica si el usuario puede resolver el fallo apartando el almacén y
    /// empezando de cero sin perder los archivos originales.
    /// </summary>
    public bool IsRecoverable =>
        Kind is StorageKeyFailureKind.MalformedKey or StorageKeyFailureKind.KeyMismatch;

    public static StorageKeyAccessException MalformedKey(Exception? innerException = null) =>
        new(StorageKeyFailureKind.MalformedKey, MalformedKeyMessage, innerException);

    public static StorageKeyAccessException AccessDenied(Exception? innerException = null) =>
        new(StorageKeyFailureKind.AccessDenied, AccessDeniedMessage, innerException);

    public static StorageKeyAccessException TemporarilyUnavailable(Exception? innerException = null) =>
        new(StorageKeyFailureKind.TemporarilyUnavailable, TemporarilyUnavailableMessage, innerException);

    public static StorageKeyAccessException ProviderUnavailable(Exception? innerException = null) =>
        new(StorageKeyFailureKind.ProviderUnavailable, ProviderUnavailableMessage, innerException);
}
