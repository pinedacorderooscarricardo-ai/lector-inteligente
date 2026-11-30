using Lector.Core.Configuration;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class TextProcessorTests
{
    private readonly TextProcessor _processor = new();

    [Fact]
    public void CollapsesRepeatedSpaces()
    {
        var result = _processor.Process("uno    dos   tres");
        Assert.DoesNotContain("  ", result.SpokenText);
    }

    [Fact]
    public void SingleLineBreakDoesNotCreateArtificialPause()
    {
        var result = _processor.Process("primera línea\nsegunda línea");
        Assert.Equal("primera línea segunda línea", result.SpokenText);
    }

    [Fact]
    public void ParagraphCreatesSentencePause()
    {
        var result = _processor.Process("primera línea\n\nsegunda línea");
        Assert.Contains("primera línea. segunda línea", result.SpokenText);
    }

    [Fact]
    public void PreservesPunctuation()
    {
        var result = _processor.Process("Hola, mundo. ¿Cómo estás?");
        Assert.Contains("Hola, mundo. ¿Cómo estás?", result.SpokenText);
    }

    [Fact]
    public void HandlesMultilingualText()
    {
        var result = _processor.Process("Hello, world. 123 café 😊");
        Assert.Contains("Hello", result.SpokenText);
        Assert.Contains("ciento veintitrés", result.SpokenText);
    }

    [Fact]
    public void AppliesCustomPronunciation()
    {
        var options = new TextProcessingOptions
        {
            CustomPronunciations = new Dictionary<string, string> { ["API"] = "a pe i" }
        };
        var result = _processor.Process("La API funciona", options);
        Assert.Contains("a pe i", result.SpokenText);
    }

    [Fact]
    public void CustomPronunciationValueIsLiteralText()
    {
        var options = new TextProcessingOptions
        {
            CustomPronunciations = new Dictionary<string, string> { ["API"] = "a pe i $&" }
        };
        var result = _processor.Process("La API funciona", options);
        // El '$' se conserva literalmente (el procesador de símbolos lo narra
        // después como "dólares"); con la bug antigua se sustituía por "API".
        Assert.Contains("a pe i dólares", result.SpokenText);
        Assert.DoesNotContain("API", result.SpokenText);
    }

    [Fact]
    public void EmptyInputProducesEmptyResult()
    {
        var result = _processor.Process("   ");
        Assert.True(result.IsEmpty);
    }
}
