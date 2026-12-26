using Lector.Core.Abstractions;
using Xunit;

namespace Lector.Cli.Tests;

public class ConsoleDiagnosticsSinkTests
{
    private const string LongToken = "QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWY=";

    [Fact]
    public void Log_DefaultMode_StaysBriefAndRedactsPathsSecretsAndExceptionDetail()
    {
        var output = new StringWriter();
        var sink = new ConsoleDiagnosticsSink(error: output);
        var exception = CaptureThrown(
            $@"No se pudo abrir C:\Users\ana\Documents\privado.txt con token {LongToken}",
            new IOException(@"Password=secreto123;Data Source=C:\Users\ana\lector.db"));

        sink.Log(DiagnosticLevel.Error, @"Motor C:\Users\ana\app",
            $@"Fallo en C:\Users\ana\Documents\privado.txt con {LongToken}", exception);

        var line = Assert.Single(output.ToString()
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("[Error]", line, StringComparison.Ordinal);
        Assert.Contains("[ruta]", line, StringComparison.Ordinal);
        Assert.Contains("[dato]", line, StringComparison.Ordinal);
        Assert.Contains("(InvalidOperationException)", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privado.txt", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lector.db", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secreto123", line, StringComparison.Ordinal);
        Assert.DoesNotContain(LongToken, line, StringComparison.Ordinal);
        Assert.DoesNotContain("No se pudo abrir", line, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Log_DetailedMode_KeepsStackTraceAndInnerExceptionButRedactsSecrets()
    {
        var output = new StringWriter();
        var sink = new ConsoleDiagnosticsSink(detailed: true, error: output);
        var exception = CaptureThrown(
            $@"Fallo en C:\Users\ana\Documents\privado.txt con {LongToken}",
            new IOException(@"Password=secreto123;Data Source=C:\Users\ana\lector.db"));

        sink.Log(DiagnosticLevel.Error, "Motor", "No se pudo sintetizar.", exception);

        var text = output.ToString();
        Assert.Contains("[Error] Motor: No se pudo sintetizar. (InvalidOperationException)",
            text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
        Assert.Contains("IOException", text, StringComparison.Ordinal);
        Assert.Contains("   at ", text, StringComparison.Ordinal);
        Assert.Contains("[ruta]", text, StringComparison.Ordinal);
        Assert.Contains("[dato]", text, StringComparison.Ordinal);
        Assert.Contains("Password=[dato]", text, StringComparison.Ordinal);
        Assert.Contains("Data Source=[dato]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privado.txt", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lector.db", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secreto123", text, StringComparison.Ordinal);
        Assert.DoesNotContain(LongToken, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("si", true)]
    [InlineData("sí", true)]
    [InlineData("yes", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(null, false)]
    public void IsDetailedRequested_RequiresExplicitTruthyValue(string? value, bool expected)
    {
        Assert.Equal(expected, ConsoleDiagnosticsSink.IsDetailedRequested(value));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static Exception CaptureThrown(string message, Exception inner)
    {
        try
        {
            throw new InvalidOperationException(message, inner);
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
