using Lector.Cli.Presentation;
using Xunit;

namespace Lector.Cli.Tests;

public class CliErrorPresenterTests
{
    [Fact]
    public void ShowException_PrintsStableMessageWithoutLocalDetails()
    {
        var console = new FakeConsole();
        var presenter = new CliErrorPresenter(console);
        Exception exception;
        try
        {
            throw new IOException(@"No se pudo abrir C:\Users\ana\Documents\privado.txt");
        }
        catch (Exception caught)
        {
            exception = caught;
        }

        presenter.ShowException(exception);

        Assert.Equal($"Error: No se pudo acceder al archivo.{Environment.NewLine}",
            console.ErrorText);
        Assert.DoesNotContain("Users", console.ErrorText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privado.txt", console.ErrorText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ShowException_AuthoredMessageIsSingleLineAndRedactsLocalPaths()
    {
        var console = new FakeConsole();
        var presenter = new CliErrorPresenter(console);
        var exception = new InvalidDataException(
            "No se pudo leer C:\\Users\\ana\\Documents\\privado.txt\r\ndetalle interno");

        presenter.ShowException(exception);

        var line = Assert.Single(console.ErrorText
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("Error: No se pudo leer [ruta] detalle interno", line);
        Assert.DoesNotContain("Users", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privado.txt", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ShowOptionError_RedactsLocalPathsAndFlattensControlCharacters()
    {
        var console = new FakeConsole();
        var presenter = new CliErrorPresenter(console);

        presenter.ShowOptionError("Valor no válido 'C:\\Users\\ana\\privado.txt'\nsegunda línea");

        var line = Assert.Single(console.ErrorText
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("[ruta]", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privado.txt", line, StringComparison.OrdinalIgnoreCase);
    }
}
