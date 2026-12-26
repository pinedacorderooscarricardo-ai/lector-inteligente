using System.IO;
using Lector.Shared.Errors;
using Xunit;

namespace Lector.Core.Tests;

public class UserFacingErrorsTests
{
    [Fact]
    public void HidesAbsolutePathFromFileNotFoundException()
    {
        var ex = new FileNotFoundException("No se pudo encontrar el archivo.", @"C:\Usuarios\ana\secreto.txt");

        var message = UserFacingErrors.Describe(ex);

        Assert.DoesNotContain("Usuarios", message);
        Assert.DoesNotContain("secreto.txt", message);
        Assert.Equal("No se encontró el archivo.", message);
    }

    [Fact]
    public void HidesInternalDetailsFromInvalidOperationException()
    {
        var ex = new InvalidOperationException("SQLITE_BUSIN (9): fallo interno en e_sqlite3.dll");

        Assert.Equal("La operación no se pudo completar.", UserFacingErrors.Describe(ex));
    }

    [Fact]
    public void KeepsMessagesAuthoredByOurOwnValidators()
    {
        var ex = new InvalidDataException("El documento supera el límite de 50 MB.");

        Assert.Equal("El documento supera el límite de 50 MB.", UserFacingErrors.Describe(ex));
    }

    [Fact]
    public void KeepsStorageKeyMismatchMessage()
    {
        var ex = new StorageKeyMismatchException();

        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal(StorageKeyFailureKind.KeyMismatch, ex.Kind);
        Assert.True(ex.IsRecoverable);
        Assert.Equal(StorageKeyMismatchException.DefaultMessage, UserFacingErrors.Describe(ex));
    }

    [Theory]
    [InlineData(StorageKeyFailureKind.MalformedKey, StorageKeyAccessException.MalformedKeyMessage)]
    [InlineData(StorageKeyFailureKind.AccessDenied, StorageKeyAccessException.AccessDeniedMessage)]
    [InlineData(StorageKeyFailureKind.TemporarilyUnavailable, StorageKeyAccessException.TemporarilyUnavailableMessage)]
    [InlineData(StorageKeyFailureKind.ProviderUnavailable, StorageKeyAccessException.ProviderUnavailableMessage)]
    public void KeepsTypedStorageKeyErrorMessageWithoutLeakingInnerDetails(
        StorageKeyFailureKind kind, string expected)
    {
        var ex = new StorageKeyAccessException(kind, expected,
            new IOException(@"fallo en C:\Usuarios\ana\secreto.key"));

        var message = UserFacingErrors.Describe(ex);

        Assert.Equal(expected, message);
        Assert.DoesNotContain("Usuarios", message);
        Assert.DoesNotContain("secreto.key", message);
        Assert.Equal(kind is StorageKeyFailureKind.MalformedKey, ex.IsRecoverable);
    }

    [Fact]
    public void KeepsUserFacingVoiceErrorsThrownAsNotSupported()
    {
        const string message = "La voz 'remote' no está instalada en este dispositivo.";

        // Los mensajes redactados de EnsureHasEngines y de los sintetizadores de
        // plataforma usan NotSupportedException para llegar sin alterar a la CLI.
        Assert.Equal(message, UserFacingErrors.Describe(new NotSupportedException(message)));
        Assert.Equal("La operación no se pudo completar.",
            UserFacingErrors.Describe(new InvalidOperationException(message)));
    }

    [Fact]
    public void MapsCancellationAndAccessErrors()
    {
        Assert.Equal("Operación cancelada.",
            UserFacingErrors.Describe(new OperationCanceledException()));
        Assert.Equal("No hay permisos para acceder al archivo.",
            UserFacingErrors.Describe(new UnauthorizedAccessException("acceso denegado")));
    }

    [Fact]
    public void RedactsInvalidDataThrownByForeignComponents()
    {
        // Un descompresor ajeno lanza InvalidDataException con detalles internos:
        // no debe llegar su mensaje al usuario, solo el genérico.
        using var stream = new MemoryStream(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            using var archive = new System.IO.Compression.ZipArchive(stream);
            _ = archive.Entries.Count;
        });

        Assert.Equal("El archivo no tiene un formato válido.", UserFacingErrors.Describe(ex));
    }

    [Fact]
    public void RedactsNotSupportedThrownByForeignComponents()
    {
        using var stream = new MemoryStream(new byte[4], writable: false);
        var ex = Assert.Throws<NotSupportedException>(() => stream.WriteByte(1));

        Assert.Equal("La operación solicitada no está disponible.", UserFacingErrors.Describe(ex));
    }

    // Contrato: los mensajes de InvalidDataException y NotSupportedException solo
    // se conservan cuando los lanzó código propio (Lector.*); los de componentes
    // ajenos se redactan. Cualquier otro tipo se sustituye por un mensaje
    // genérico: ningún detalle del equipo llega al usuario.
    [Fact]
    public void RedactsDetailsFromGenericException()
    {
        var ex = new Exception("No se pudo abrir C:\\Usuarios\\ana\\secreto.dll");

        Assert.Equal("Se produjo un error inesperado.", UserFacingErrors.Describe(ex));
    }

    [Theory]
    [InlineData(typeof(InvalidDataException), "El documento supera el límite de 50 MB.")]
    [InlineData(typeof(NotSupportedException), "Formato no soportado por el importador.")]
    public void OnlyOurControlledExceptionTypesKeepTheirMessage(Type type, string message)
    {
        var ex = (Exception)Activator.CreateInstance(type, message)!;

        Assert.Equal(message, UserFacingErrors.Describe(ex));
    }

    [Theory]
    [InlineData(typeof(FileNotFoundException))]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(OperationCanceledException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(Exception))]
    public void EveryOtherExceptionTypeRedactsItsMessage(Type type)
    {
        var ex = (Exception)Activator.CreateInstance(type,
            "fallo en C:\\Usuarios\\ana\\secreto.dll (detalle interno)")!;

        var message = UserFacingErrors.Describe(ex);

        Assert.DoesNotContain("Usuarios", message);
        Assert.DoesNotContain("secreto.dll", message);
        Assert.DoesNotContain("detalle interno", message);
    }
}
