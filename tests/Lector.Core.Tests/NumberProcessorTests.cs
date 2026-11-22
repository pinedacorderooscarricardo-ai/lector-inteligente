using Lector.Core.Configuration;
using Lector.Core.NumberProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class NumberProcessorTests
{
    private readonly NumberProcessor _processor = new();

    [Fact]
    public void ConvertsIntegerToWords()
    {
        var result = _processor.Process("1250");
        Assert.Equal("mil doscientos cincuenta", result);
    }

    [Fact]
    public void ConvertsLargeNumber()
    {
        var result = _processor.Process("2000000");
        Assert.Equal("dos millones", result);
    }

    [Fact]
    public void ConvertsDecimal()
    {
        var result = _processor.Process("3.14");
        Assert.Equal("tres coma uno cuatro", result);
    }

    [Fact]
    public void ConvertsNegative()
    {
        var result = _processor.Process("-5");
        Assert.Equal("menos cinco", result);
    }

    [Fact]
    public void ConvertsPercent()
    {
        var result = _processor.Process("50%");
        Assert.Equal("cincuenta por ciento", result);
    }

    [Fact]
    public void PreservesVersionNumber()
    {
        var result = _processor.Process("versión 1.2.3");
        Assert.Contains("uno punto dos punto tres", result);
    }

    [Fact]
    public void PreservesIdentifierContainingDigit()
    {
        var result = _processor.Process("item2");
        Assert.Equal("item2", result);
    }

    [Fact]
    public void ConvertsTime()
    {
        var result = _processor.Process("Son las 10:30");
        Assert.Contains("las diez y treinta", result);
    }

    [Fact]
    public void DigitsModeReadsEachDigit()
    {
        var result = _processor.Process("1250", new NumberProcessingOptions { Mode = NumberMode.Digits });
        Assert.Equal("uno dos cinco cero", result);
    }
}
