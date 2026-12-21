using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Resolución del destino de un salto por párrafo, aislada del motor: contrato de
/// <see cref="ParagraphNavigation.ResolveTarget"/> con metadatos coherentes,
/// ausentes, irregulares y deltas extremos (sin desbordamiento).
/// </summary>
public class ParagraphNavigationTests
{
    private static TextSegment Seg(int fragmento, int parrafo, int totalParrafos, int totalFragmentos) =>
        new($"f{fragmento}", fragmento * 2, 1, fragmento, totalFragmentos, parrafo, totalParrafos);

    // 5 fragmentos en 3 párrafos: p0={0,1}, p1={2,3}, p2={4}.
    private static TextSegment[] TresParrafos() =>
    [
        Seg(0, 0, 3, 5), Seg(1, 0, 3, 5), Seg(2, 1, 3, 5), Seg(3, 1, 3, 5), Seg(4, 2, 3, 5)
    ];

    [Fact]
    public void DeltaCeroODocumentoVacio_NoTieneDestino()
    {
        Assert.Null(ParagraphNavigation.ResolveTarget(0, 5, TresParrafos(), 0));
        Assert.Null(ParagraphNavigation.ResolveTarget(0, 0, [], 1));
        Assert.Null(ParagraphNavigation.ResolveTarget(0, 0, null, -1));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    public void IndiceActualFueraDeRango_DevuelveNull(int actual)
    {
        Assert.Null(ParagraphNavigation.ResolveTarget(actual, 5, TresParrafos(), 1));
    }

    [Fact]
    public void SinMetadatosDeParrafo_DegradaASaltoPorFragmento()
    {
        // Sin segmentos, con ParagraphCount == 0 o con menos segmentos que el total:
        // el destino es el fragmento actual + delta, acotado al documento.
        Assert.Equal(2, ParagraphNavigation.ResolveTarget(0, 5, null, 2));
        Assert.Equal(0, ParagraphNavigation.ResolveTarget(2, 5, null, -9));
        Assert.Equal(4, ParagraphNavigation.ResolveTarget(2, 5, null, 99));

        var sinParrafos = new[]
        {
            new TextSegment("a", 0, 1, 0, 5), new TextSegment("b", 1, 1, 1, 5),
            new TextSegment("c", 2, 1, 2, 5), new TextSegment("d", 3, 1, 3, 5),
            new TextSegment("e", 4, 1, 4, 5)
        };
        Assert.Equal(3, ParagraphNavigation.ResolveTarget(1, 5, sinParrafos, 2));

        var irregulares = new[] { Seg(0, 0, 1, 2), Seg(1, 0, 1, 2) };
        Assert.Equal(3, ParagraphNavigation.ResolveTarget(1, 5, irregulares, 2));
    }

    [Fact]
    public void MismoDestinoQueElActual_DevuelveNullParaNoReiniciarLaSesion()
    {
        Assert.Null(ParagraphNavigation.ResolveTarget(0, 1, [Seg(0, 0, 1, 1)], -1));
        Assert.Null(ParagraphNavigation.ResolveTarget(4, 5, TresParrafos(), 1));
    }

    [Theory]
    [InlineData(0, 1, 2)] // inicio del párrafo 0 -> primer fragmento del 1
    [InlineData(1, 1, 2)] // mitad del párrafo 0 -> primer fragmento del 1
    [InlineData(2, 1, 4)] // inicio del párrafo 1 -> primer fragmento del 2
    [InlineData(0, 2, 4)] // dos párrafos adelante
    [InlineData(2, 99, 4)] // se detiene en el último párrafo
    public void HaciaDelante_VaAlPrimerFragmentoDelParrafoDestino(int actual, int delta, int esperado)
    {
        Assert.Equal(esperado, ParagraphNavigation.ResolveTarget(actual, 5, TresParrafos(), delta));
    }

    [Theory]
    [InlineData(1, -1, 0)]  // mitad del párrafo 0 -> su inicio
    [InlineData(3, -1, 2)]  // mitad del párrafo 1 -> su inicio
    [InlineData(2, -1, 0)]  // inicio del párrafo 1 -> párrafo anterior
    [InlineData(4, -1, 2)]  // inicio del párrafo 2 -> párrafo anterior
    [InlineData(4, -2, 0)]
    [InlineData(5, -2, 2)]  // 6 fragmentos, 3 párrafos: mitad del 2 -> paso extra
    [InlineData(3, -99, 0)] // se detiene en el primer fragmento
    public void HaciaAtras_DesdeMitadVaAlInicioYDesdeInicioRetrocedeParrafos(int actual, int delta, int esperado)
    {
        var segmentos = actual >= 5
            ? new[] { Seg(0, 0, 3, 6), Seg(1, 0, 3, 6), Seg(2, 1, 3, 6), Seg(3, 1, 3, 6), Seg(4, 2, 3, 6), Seg(5, 2, 3, 6) }
            : TresParrafos();
        var total = actual >= 5 ? 6 : 5;
        Assert.Equal(esperado, ParagraphNavigation.ResolveTarget(actual, total, segmentos, delta));
    }

    [Fact]
    public void DeltasExtremos_NoDesbordanYSeAcotanAlDocumento()
    {
        Assert.Equal(4, ParagraphNavigation.ResolveTarget(0, 5, TresParrafos(), int.MaxValue));
        Assert.Equal(0, ParagraphNavigation.ResolveTarget(4, 5, TresParrafos(), int.MinValue));
        Assert.Equal(4, ParagraphNavigation.ResolveTarget(0, 5, null, int.MaxValue));
        Assert.Equal(0, ParagraphNavigation.ResolveTarget(4, 5, null, int.MinValue));
    }
}
