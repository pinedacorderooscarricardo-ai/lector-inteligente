using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class SymbolProcessorTests
{
    private readonly SymbolProcessor _processor = new();

    [Fact]
    public void Interpret_TransformsCurrencyAndOperators()
    {
        var result = _processor.Process("Cuesta 5€ y 3$ mas 2*4");
        Assert.Contains("euros", result);
        Assert.Contains("dólares", result);
        Assert.Contains("multiplicado por", result);
    }

    [Fact]
    public void Literal_PronouncesExactSymbol()
    {
        var result = _processor.Process("a @ b", new SymbolProcessingOptions { Mode = SymbolMode.Literal });
        Assert.Contains("arroba", result);
    }

    // Regresión: un espacio entre el símbolo y sus vecinos anulaba el contexto
    // («foo - bar» sonaba «menos», «1 / 2» «barra», «# 5» «almohadilla»).
    [Theory]
    [InlineData("foo - bar", "guion")]
    [InlineData("foo-bar", "guion")]
    [InlineData("1 / 2", "entre")]
    [InlineData("1/2", "entre")]
    [InlineData("# 5", "número")]
    [InlineData("#5", "número")]
    public void SpacedSymbolsKeepTheirContext(string input, string expected)
    {
        Assert.Contains(expected, _processor.Process(input));
    }

    [Fact]
    public void SpacedHyphenKeepsTheSpacesOfTheText()
    {
        var result = _processor.Process("hola - mundo");
        Assert.Contains("guion", result);
        Assert.Contains("hola", result);
        Assert.Contains("mundo", result);
    }

    [Fact]
    public void Verbatim_KeepsSymbolsWithoutInterpretation()
    {
        var result = _processor.Process("a + b @ c", new SymbolProcessingOptions { Mode = SymbolMode.Verbatim });
        Assert.Equal("a + b @ c", result);
        Assert.DoesNotContain("más", result);
        Assert.DoesNotContain("arroba", result);
    }

    [Fact]
    public void Omit_DoesNotJoinWords()
    {
        var result = _processor.Process("uno( dos )tres", new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("uno dos tres", result);
        Assert.DoesNotContain("unodos", result);
    }

    [Fact]
    public void PreservesDecimalNumber()
    {
        var result = _processor.Process("El total es 1250.50", new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("1250.50", result);
    }

    [Fact]
    public void PreservesNegativeNumber()
    {
        var result = _processor.Process("Temperatura -5", new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("-5", result);
    }

    [Fact]
    public void PreservesUrlAndEmail()
    {
        var text = "Visita https://ejemplo.com/a-b?x=1 o escribe juan.perez@correo.com";
        var result = _processor.Process(text, new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("https://ejemplo.com", result);
        Assert.Contains("juan.perez@correo.com", result);
    }

    [Fact]
    public void PreservesIdentifierWithUnderscore()
    {
        var result = _processor.Process("mi_variable Final", new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("mi_variable", result);
    }

    [Fact]
    public void RespectsException()
    {
        var options = new SymbolProcessingOptions
        {
            Mode = SymbolMode.Omit,
            Exceptions = new HashSet<string> { "#" }
        };
        var result = _processor.Process("Etiqueta #ejemplo", options);
        Assert.Contains("almohadilla", result);
    }

    [Fact]
    public void AvoidsDoubleSpaces()
    {
        var result = _processor.Process("a   +   b");
        Assert.DoesNotContain("  ", result);
    }
}
