using Lector.Core.Configuration;
using Lector.Core.EmojiProcessing;
using Lector.Core.TextProcessing;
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

    // Regresión: 1️⃣ se describía como «emoji» (el catálogo no tenía «1»),
    // 1⃣ sin FE0F no se detectaba y #️⃣/*️⃣ ni se reconocían como secuencia.
    [Theory]
    [InlineData("1️⃣", "uno")]
    [InlineData("1⃣", "uno")]
    [InlineData("#️⃣", "número")]
    [InlineData("*️⃣", "asterisco")]
    public void InterpretsKeycaps(string emoji, string expected)
    {
        var result = _processor.Process($"Pulsa {emoji}");
        Assert.Contains(expected, result);
        Assert.DoesNotContain("emoji", result);
    }

    [Theory]
    [InlineData("1️⃣", "one")]
    [InlineData("#️⃣", "number")]
    [InlineData("*️⃣", "asterisk")]
    public void InterpretsKeycapsInEnglish(string emoji, string expected)
    {
        var result = _processor.Process($"Press {emoji}", new EmojiProcessingOptions
        {
            Culture = ProcessingCulture.English
        });
        Assert.Contains(expected, result);
    }

    [Theory]
    [InlineData("😊", "smiling face")]
    [InlineData("❤️", "red heart")]
    [InlineData("🚀", "rocket")]
    public void InterpretsFrequentEmojiInEnglish(string emoji, string expected)
    {
        var result = _processor.Process($"Mensaje {emoji}", new EmojiProcessingOptions
        {
            Culture = ProcessingCulture.English
        });
        Assert.Contains(expected, result);
        Assert.DoesNotContain("cara", result);
    }

    [Fact]
    public void InterpretsCompoundEmojiInEnglish()
    {
        var result = _processor.Process("👩‍💻", new EmojiProcessingOptions
        {
            Culture = ProcessingCulture.English
        });
        Assert.Contains("woman technologist", result);
    }

    [Fact]
    public void HandlesSkinToneInEnglish()
    {
        var result = _processor.Process("👍🏽", new EmojiProcessingOptions
        {
            Culture = ProcessingCulture.English
        });
        Assert.Contains("thumbs up", result);
        Assert.Contains("medium skin tone", result);
    }

    [Fact]
    public void UnknownEmojiFallsBackToEmojiInBothCultures()
    {
        // 🫠 (melting face) no está en el catálogo.
        const string unknown = "🫠";
        Assert.Equal("emoji", _processor.Process(unknown));
        Assert.Equal("emoji", _processor.Process(unknown, new EmojiProcessingOptions
        {
            Culture = ProcessingCulture.English
        }));
    }

    [Fact]
    public void DefaultCultureRemainsSpanish()
    {
        Assert.Equal(ProcessingCulture.Spanish, new EmojiProcessingOptions().Culture);
        Assert.Contains("cara sonriente", _processor.Process("😊"));
    }

    [Fact]
    public void TextProcessorPropagatesCultureToEmojiProcessor()
    {
        var result = new TextProcessor().Process("😊", new TextProcessingOptions
        {
            Culture = ProcessingCulture.English
        });
        Assert.Contains("smiling face", result.SpokenText);
        Assert.DoesNotContain("cara sonriente", result.SpokenText);
    }
}
