using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.CodeAnalysis;
using Lector.Core.NumberProcessing;
using Lector.Core.Speech;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// El texto de un documento no es confiable: ningún patrón puede bloquear el hilo
/// ni lanzar por agotamiento de tiempo (ReDoS). Los fallbacks devuelven texto
/// seguro (original o sin interpretar).
/// </summary>
public class RegexTimeoutTests
{
    [Fact]
    public void IsMatchSafe_TreatsTimeoutAsNoMatchInsteadOfThrowing()
    {
        // (a+)+$ con una 'a' final que no encaja retrocede exponencialmente.
        var pathological = new Regex(@"^(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(1));
        var input = new string('a', 64) + "!";
        var watch = Stopwatch.StartNew();

        var matched = RegexSafety.IsMatch(pathological, input, nameof(RegexTimeoutTests));

        watch.Stop();
        Assert.False(matched);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed}.");
    }

    [Fact]
    public void AdversarialTextDoesNotThrowOrBlockInAnyProcessor()
    {
        var text = AdversarialText();
        var watch = Stopwatch.StartNew();

        Assert.NotNull(new TextProcessor().Process(text));
        Assert.NotNull(new SymbolProcessor().Process(text));
        Assert.NotNull(new NumberProcessor().Process(text));
        Assert.NotNull(LanguageDetector.Detect(text));
        Assert.NotNull(new LinguisticSegmenter().Segment(text, 60));

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Tardó {watch.Elapsed}.");
    }

    [Theory]
    [InlineData(typeof(SymbolProcessor), "TokenPattern")]
    [InlineData(typeof(NumberProcessor), "TokenPattern")]
    [InlineData(typeof(LinguisticSegmenter), "ParagraphPattern")]
    [InlineData(typeof(LinguisticSegmenter), "SentencePattern")]
    [InlineData(typeof(LinguisticSegmenter), "ClausePattern")]
    [InlineData(typeof(LanguageDetector), "ShebangPattern")]
    [InlineData(typeof(LanguageDetector), "AssignmentHintPattern")]
    [InlineData(typeof(LanguageDetector), "MarkupTagPattern")]
    public void GeneratedPatternsHaveABoundedTimeout(Type owner, string method)
    {
        var pattern = (Regex)owner
            .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, null)!;

        Assert.Equal(RegexSafety.Timeout, pattern.MatchTimeout);
    }

    /// <summary>
    /// Mezcla de entradas que disparan retroceso en los patrones habituales:
    /// palabras largas sin número, cadena sin cierre, números agrupados, saltos
    /// de línea y secuencias tipo versión.
    /// </summary>
    private static string AdversarialText()
    {
        var sb = new StringBuilder();
        sb.Append(new string('a', 50_000)).Append('!');
        sb.Append('"').Append(new string('\\', 20_000));
        sb.Append(' ').Append(string.Join(',', Enumerable.Repeat("1,111", 5_000)));
        sb.Append('\n').Append(new string('\n', 10_000));
        sb.Append(' ').Append(string.Join('.', Enumerable.Repeat("x", 10_000)));
        return sb.ToString();
    }
}
