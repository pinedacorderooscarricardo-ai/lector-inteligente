using System.Text;
using Lector.Core.CodeAnalysis;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Regresión de robustez (PROMPT 07): las interpolaciones anidadas no pueden
/// desbordar la pila. Un StackOverflowException no es capturable y mataría el
/// proceso con una entrada adversarial del tipo `${`${`${…`.
/// </summary>
public class InterpolationDepthTests
{
    private const int Depth = 10_000;

    private static string NestedTemplate(int depth)
    {
        var sb = new StringBuilder(depth * 3 + 1);
        for (var i = 0; i < depth; i++) sb.Append("`${");
        sb.Append('x');
        for (var i = 0; i < depth; i++) sb.Append("}`");
        return sb.ToString();
    }

    [Fact]
    public void Lexer_DeeplyNestedInterpolationDoesNotOverflow()
    {
        var tokens = SourceLexer.Tokenize(NestedTemplate(Depth), "javascript");

        Assert.NotEmpty(tokens);
    }

    [Fact]
    public void ExpressionNarrator_DeeplyNestedInterpolationDoesNotOverflow()
    {
        var tokens = SourceLexer.Tokenize(NestedTemplate(Depth), "javascript");

        var narrated = ExpressionNarrator.NarrateTokens(tokens,
            ProcessingCulture.Spanish, NarrationPolicy.Default);

        Assert.False(string.IsNullOrWhiteSpace(narrated));
    }
}
