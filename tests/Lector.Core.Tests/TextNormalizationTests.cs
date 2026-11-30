using Lector.Core.TextProcessing;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Caracterización del helper nuevo compartido: colapsa también los saltos de
/// línea, a diferencia del pipeline de texto que conserva párrafos.
/// </summary>
public class TextNormalizationTests
{
    [Fact]
    public void CollapseWhitespace_CollapsesNewlinesAndTabs()
    {
        Assert.Equal("a b c", TextNormalization.CollapseWhitespace("a \n b\t c"));
    }

    [Fact]
    public void CollapseWhitespace_ReturnsEmptyForWhitespaceOnly()
    {
        Assert.Equal(string.Empty, TextNormalization.CollapseWhitespace(" \n\t "));
    }
}
