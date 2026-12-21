using System.Text.RegularExpressions;
using Lector.Core.Configuration;
using Lector.Core.EmojiProcessing;
using Lector.Core.NumberProcessing;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Caracterización de las rutas rápidas de rendimiento: cuando el texto no tiene
/// nada que transformar, cada procesador debe devolver exactamente el mismo texto
/// que la ruta general (incluida la normalización de espacios), no una variante.
/// Estos casos fijan la equivalencia que la optimización da por demostrada.
/// </summary>
public class PerformanceEquivalenceTests
{
    [Theory]
    [InlineData("texto normal, sin nada que cambiar.")]
    [InlineData("con\ttabulación y\nsalto interior")]
    [InlineData("  extremos  ")]
    [InlineData("a  b\tc\n\nd")]
    [InlineData("")]
    public void NumberProcessor_WithoutDigits_KeepsWhitespaceNormalization(string text)
    {
        // Sin dígitos, el patrón de tokens no transforma nada: el único cambio
        // es el colapso final (\s{2,} → ' ' y Trim), que la ruta rápida conserva.
        var expected = Regex.Replace(text, @"\s{2,}", " ").Trim();
        Assert.Equal(expected, new NumberProcessor().Process(text));
    }

    [Theory]
    [InlineData("texto normal, sin emojis.")]
    [InlineData("con\ttabulación y\nsalto interior")]
    [InlineData("  extremos  ")]
    [InlineData("")]
    public void EmojiProcessor_WithoutEmojis_OnlyCollapsesWhitespace(string text)
    {
        Assert.Equal(TextNormalization.CollapseWhitespace(text), new EmojiProcessor().Process(text));
    }

    [Theory]
    [InlineData("texto normal. con pausas, y puntos.")]
    [InlineData("con\ttabulación y\nsalto interior")]
    [InlineData("  extremos  ")]
    [InlineData("")]
    public void SymbolProcessor_WithoutCatalogSymbols_OnlyCollapsesWhitespace(string text)
    {
        var expected = TextNormalization.CollapseWhitespace(text);
        Assert.Equal(expected, new SymbolProcessor().Process(text));
        Assert.Equal(expected, new SymbolProcessor().Process(text,
            new SymbolProcessingOptions { Mode = SymbolMode.Verbatim }));
    }

    [Fact]
    public void TextNormalization_AlreadyCollapsed_ReturnsSameInstance()
    {
        const string text = "texto ya normalizado, sin espacios dobles.";
        Assert.Same(text, TextNormalization.CollapseWhitespace(text));
    }

    [Fact]
    public void TextNormalization_WithSomethingToCollapse_ReturnsNewText()
    {
        const string text = "texto  con\truido\n";
        Assert.Equal("texto con ruido", TextNormalization.CollapseWhitespace(text));
    }
}
