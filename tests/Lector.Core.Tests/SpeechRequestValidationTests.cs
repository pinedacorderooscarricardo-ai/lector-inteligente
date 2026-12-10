using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// La validación de rangos debe rechazar también NaN (que supera en falso
/// las comparaciones directas) y los infinitos, no solo los valores fuera
/// de rango.
/// </summary>
public class SpeechRequestValidationTests
{
    [Theory]
    [InlineData(double.NaN, 1.0, 1.0)]
    [InlineData(1.0, double.NaN, 1.0)]
    [InlineData(1.0, 1.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 1.0, 1.0)]
    [InlineData(1.0, double.NegativeInfinity, 1.0)]
    [InlineData(1.0, 1.0, double.PositiveInfinity)]
    public void Validate_RejectsNonFiniteParameters(double rate, double volume, double pitch)
    {
        var request = new SpeechRequest("hola", Rate: rate, Volume: volume, Pitch: pitch);

        Assert.Throws<ArgumentOutOfRangeException>(() => request.Validate());
    }

    [Fact]
    public void Validate_AcceptsBoundaryValues()
    {
        Assert.NotNull(new SpeechRequest("hola", Rate: 0.1, Volume: 0.0, Pitch: 0.0).Validate());
        Assert.NotNull(new SpeechRequest("hola", Rate: 5.0, Volume: 1.0, Pitch: 2.0).Validate());
    }
}
