namespace Lector.Shared.Errors;

/// <summary>
/// La clave actual del almacén no corresponde a la base de datos cifrada: los
/// datos siguen en disco, pero no se pueden leer con esa clave. El host debe
/// ofrecer apartar la base y empezar de cero en lugar de fallar al arrancar.
/// </summary>
public sealed class StorageKeyMismatchException : StorageKeyAccessException
{
    public const string DefaultMessage = KeyMismatchMessage;

    public StorageKeyMismatchException() : base(StorageKeyFailureKind.KeyMismatch, DefaultMessage) { }

    public StorageKeyMismatchException(Exception innerException)
        : base(StorageKeyFailureKind.KeyMismatch, DefaultMessage, innerException) { }
}
