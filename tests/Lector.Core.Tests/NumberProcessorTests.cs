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
    public void ConvertsEnglishPercent()
    {
        var result = _processor.Process("50%",
            new NumberProcessingOptions { Culture = ProcessingCulture.English });
        Assert.Equal("fifty percent", result);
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

    [Fact]
    public void VerbatimModeKeepsNumbersUnchanged()
    {
        var result = _processor.Process("Total 1250",
            new NumberProcessingOptions { Mode = NumberMode.Verbatim });

        Assert.Equal("Total 1250", result);
    }

    [Fact]
    public void ConvertsEnglishDecimalWithThousandsSeparator()
    {
        var result = _processor.Process("1,000.50",
            new NumberProcessingOptions { Culture = ProcessingCulture.English });

        Assert.Equal("one thousand point five zero", result);
    }

    [Theory]
    [InlineData("1,000", "one thousand")]
    [InlineData("10,000", "ten thousand")]
    [InlineData("1,234,567", "one million two hundred thirty-four thousand five hundred sixty-seven")]
    [InlineData("-1,000", "minus one thousand")]
    public void ConvertsEnglishGroupedInteger(string input, string expected)
    {
        var result = _processor.Process(input,
            new NumberProcessingOptions { Culture = ProcessingCulture.English });

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.000", "mil")]
    [InlineData("1.234.567", "un millón doscientos treinta y cuatro mil quinientos sesenta y siete")]
    [InlineData("-1.000", "menos mil")]
    public void ConvertsSpanishGroupedInteger(string input, string expected)
    {
        var result = _processor.Process(input,
            new NumberProcessingOptions { Culture = ProcessingCulture.Spanish });

        Assert.Equal(expected, result);
    }

    [Fact]
    public void KeepsSpanishDecimalWithTwoFractionDigits()
    {
        Assert.Equal("tres coma uno cuatro", _processor.Process("3.14"));
    }

    [Fact]
    public void ConvertsSpanishDecimalWithThousandsSeparator()
    {
        var result = _processor.Process("1.000,50",
            new NumberProcessingOptions { Culture = ProcessingCulture.Spanish });

        Assert.Equal("mil coma cinco cero", result);
    }

    [Fact]
    public void PreservesVersionWithExplicitPrefix()
    {
        var result = _processor.Process("v1.234.567");

        Assert.Equal("uno punto dos tres cuatro punto cinco seis siete", result);
    }

    // Regresión: -long.MinValue desbordaba al negarse y causaba StackOverflow.
    [Fact]
    public void ConvertsLongMinValueWithoutOverflow()
    {
        var spanish = _processor.Process(long.MinValue.ToString());
        Assert.StartsWith("menos ", spanish);
        Assert.Contains("trillones", spanish);

        var english = _processor.Process(long.MinValue.ToString(),
            new NumberProcessingOptions { Culture = ProcessingCulture.English });
        Assert.StartsWith("minus ", english);
        Assert.Contains("quintillion", english);
    }

    // Regresión: los cocientes por encima de 999 salían del índice de las tablas.
    [Fact]
    public void ConvertsNumbersBeyondTrillions()
    {
        Assert.Equal("mil billones", _processor.Process("1000000000000000"));
        Assert.Equal("un billón", _processor.Process("1000000000000"));
        Assert.Equal("mil millones", _processor.Process("1000000000"));

        Assert.Equal("one quadrillion", _processor.Process("1000000000000000",
            new NumberProcessingOptions { Culture = ProcessingCulture.English }));
        Assert.Equal("one trillion", _processor.Process("1000000000000",
            new NumberProcessingOptions { Culture = ProcessingCulture.English }));
    }

    // Regresión: \d de .NET también coincide con dígitos Unicode (Nd).
    [Fact]
    public void UnicodeDigitsDoNotThrow()
    {
        var options = new NumberProcessingOptions { Mode = NumberMode.Digits };
        Assert.Equal("１ ２ ３", _processor.Process("１２３", options));
        Assert.Equal("١ ٢ ٣", _processor.Process("١٢٣", options));
        Assert.Contains("١", _processor.Process("3.١٤"));
    }

    // Regresión: el grupo de miles se comía las 3 primeras cifras de un decimal
    // con más de 3 decimales ("3.14159" → "tres mil ciento cuarenta y uno, ...").
    [Theory]
    [InlineData("3.14159", "tres coma uno cuatro uno cinco nueve")]
    [InlineData("0.0001", "cero coma cero cero cero uno")]
    [InlineData("12.34567", "doce coma tres cuatro cinco seis siete")]
    [InlineData("1.234.567", "un millón doscientos treinta y cuatro mil quinientos sesenta y siete")]
    [InlineData("1.000,50", "mil coma cinco cero")]
    [InlineData("1,000.50", "mil coma cinco cero")]
    public void DecimalWithManyFractionDigitsIsNotSplitIntoGroups(string input, string expected)
    {
        Assert.Equal(expected, _processor.Process(input,
            new NumberProcessingOptions { Culture = ProcessingCulture.Spanish }));
    }

    [Theory]
    [InlineData("1,2345", "one point two three four five")]
    [InlineData("1,000.50", "one thousand point five zero")]
    [InlineData("1,234,567", "one million two hundred thirty-four thousand five hundred sixty-seven")]
    public void EnglishDecimalsWithManyFractionDigitsAreNotSplitIntoGroups(string input, string expected)
    {
        Assert.Equal(expected, _processor.Process(input,
            new NumberProcessingOptions { Culture = ProcessingCulture.English }));
    }

    // Regresión: un entero fuera de Int64 se devolvía como dígitos crudos al TTS.
    [Fact]
    public void IntegersBeyondInt64AreReadDigitByDigit()
    {
        var positive = _processor.Process("12345678901234567890");
        Assert.Equal("uno dos tres cuatro cinco seis siete ocho nueve cero uno dos tres cuatro cinco seis siete ocho nueve cero", positive);

        var negative = _processor.Process("-99999999999999999999");
        Assert.StartsWith("menos nueve nueve nueve", negative);

        var english = _processor.Process("12345678901234567890",
            new NumberProcessingOptions { Culture = ProcessingCulture.English });
        Assert.StartsWith("one two three four five", english);
    }

    // Regresión: el año de dos cifras se narraba siempre en español.
    [Fact]
    public void EnglishTwoDigitYearUsesEnglishWords()
    {
        var result = _processor.Process("12/25/24",
            new NumberProcessingOptions { Culture = ProcessingCulture.English });
        Assert.Equal("twelve twenty-five two thousand twenty-four", result);
    }
}
