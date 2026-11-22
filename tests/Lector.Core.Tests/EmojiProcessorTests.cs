using Lector.Core.Configuration;
using Lector.Core.EmojiProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class EmojiProcessorTests
{
    private readonly EmojiProcessor _processor = new();

    [Fact]
    public void InterpretsSimpleEmoji()
    {
        var result = _processor.Process("Hoy estoy feliz 😊");
        Assert.Contains("cara sonriente", result);
    }

    [Fact]
    public void OmitsEmoji()
    {
        var result = _processor.Process("Hoy estoy feliz 😊", new EmojiProcessingOptions { Mode = EmojiMode.Omit });
        Assert.DoesNotContain("sonriente", result);
        Assert.Contains("Hoy estoy feliz", result);
    }

    [Fact]
    public void InterpretsCompoundEmoji()
    {
        var result = _processor.Process("👨‍👩‍👧‍👦");
        Assert.Contains("familia", result);
    }

    [Fact]
    public void SuppressesRepeatedDescriptions()
    {
        var result = _processor.Process("😊😊😊");
        Assert.Equal(1, result.Split("cara sonriente").Length - 1);
    }

    [Fact]
    public void HandlesSkinTone()
    {
        var result = _processor.Process("👍🏽");
        Assert.Contains("pulgar arriba", result);
        Assert.Contains("tono de piel", result);
    }
}
