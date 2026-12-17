using Lector.Cli.Configuration;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// Los rangos de velocidad y volumen se validan en un único lugar, compartido
/// por el parser de opciones y los comandos de configuración.
/// </summary>
public class CliOptionValidatorTests
{
    [Theory]
    [InlineData("0.5", 0.5)]
    [InlineData("1", 1.0)]
    [InlineData("1.25", 1.25)]
    [InlineData("2.0", 2.0)]
    public void TryParseRate_AcceptsTheDocumentedRange(string value, double expected)
    {
        Assert.True(CliOptionValidator.TryParseRate(value, out var rate));
        Assert.Equal(expected, rate, 3);
    }

    [Theory]
    [InlineData("0.49")]
    [InlineData("2.01")]
    [InlineData("abc")]
    [InlineData("1,5")] // cultura invariante: la coma no es separador decimal
    [InlineData("NaN")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseRate_RejectsOutOfRangeOrInvalid(string? value)
    {
        Assert.False(CliOptionValidator.TryParseRate(value, out _));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("60", 60)]
    [InlineData("100", 100)]
    public void TryParseVolume_AcceptsTheDocumentedRange(string value, int expected)
    {
        Assert.True(CliOptionValidator.TryParseVolume(value, out var volume));
        Assert.Equal(expected, volume);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("")]
    public void TryParseVolume_RejectsOutOfRangeOrInvalid(string value)
    {
        Assert.False(CliOptionValidator.TryParseVolume(value, out _));
    }
}
