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

    // Contrato: solo InvalidDataException y NotSupportedException pueden filtrar
    // su mensaje original, porque todas nuestras excepciones de esos tipos se
    // lanzan con texto controlado (límites, formato, etc.). Cualquier otro tipo
    // se sustituye por un mensaje genérico: ningún detalle del equipo llega al usuario.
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
