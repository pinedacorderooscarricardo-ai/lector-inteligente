using Lector.Core.CodeAnalysis;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Robustez de los escapes Unicode (PROMPT 07): un escape de surrogate
/// (\u{D800}, \U0000D800) no puede lanzar desde char.ConvertFromUtf32.
/// </summary>
public class UnicodeEscapeRobustnessTests
{
    [Theory]
    [InlineData("texto \\u{D800} fin")]
    [InlineData("texto \\u{DFFF} fin")]
    [InlineData("texto \\U0000D800 fin")]
    public void SurrogateEscapesDoNotThrow(string content)
    {
        var tokens = SourceLexer.Tokenize($"\"{content}\"", "javascript");

        var narrated = ExpressionNarrator.NarrateTokens(tokens,
            ProcessingCulture.Spanish, NarrationPolicy.Default);

        Assert.False(string.IsNullOrWhiteSpace(narrated));
    }

    [Fact]
    public void ValidAstralEscapeIsStillDecoded()
    {
        var tokens = SourceLexer.Tokenize("\"\\u{1F600}\"", "javascript");

        var narrated = ExpressionNarrator.NarrateTokens(tokens,
            ProcessingCulture.Spanish, NarrationPolicy.Default);

        Assert.Contains("😀", narrated, StringComparison.Ordinal);
    }
}
