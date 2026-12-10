using Lector.Core.Reading;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class ReadingRequestFactoryTests
{
    private static ReadingPreferences Preferences(
        bool code = false, string mode = "Natural", string culture = "Español",
        bool symbols = true, string symbolMode = "Interpret", string emoji = "Interpret",
        string numbers = "Contextual", double rate = 1.0) =>
        new(code, mode, culture, symbols, symbolMode, emoji, numbers, rate);

    [Fact]
    public void MapsTechnicalModeEnglishCultureAndVoice()
    {
        var request = ReadingRequestFactory.Create("x = 1",
            Preferences(code: true, mode: "Técnico", culture: "English", rate: 1.25), "voz-1");

        Assert.Equal(ReadingInputKind.Code, request.Kind);
        Assert.Equal(CodeReadingMode.TechnicalFallback, request.CodeMode);
        Assert.Equal(CodeReadingMode.TechnicalFallback, request.CodeOptions!.Mode);
        Assert.Equal(ProcessingCulture.English, request.TextOptions!.Culture);
        Assert.Equal("en-US", request.Playback!.Culture);
        Assert.Equal("voz-1", request.Playback.VoiceId);
        Assert.Equal(1.25, request.Playback.Rate);
        Assert.Equal(string.Empty, request.Playback.SpokenText);
    }

    [Fact]
    public void DisabledSymbolsBecomeVerbatimAndUseDefaultCulture()
    {
        var request = ReadingRequestFactory.Create("hola", Preferences(symbols: false), null);

        Assert.Equal(ReadingInputKind.PlainText, request.Kind);
        Assert.Equal(SymbolMode.Verbatim, request.TextOptions!.SymbolMode);
        Assert.Equal(ProcessingCulture.Spanish, request.TextOptions.Culture);
        Assert.Equal("es-ES", request.Playback!.Culture);
    }

    [Fact]
    public void UnknownEnumStringsFallBackToDefaults()
    {
        var request = ReadingRequestFactory.Create("hola",
            Preferences(symbolMode: "no válido", emoji: "no válido", numbers: "no válido"), null);

        Assert.Equal(SymbolMode.Interpret, request.TextOptions!.SymbolMode);
        Assert.Equal(EmojiMode.Interpret, request.TextOptions.EmojiMode);
        Assert.Equal(NumberMode.Contextual, request.TextOptions.NumberMode);
        Assert.Equal(CodeReadingMode.Natural, request.CodeMode);
    }

    [Fact]
    public void ExplanationModeIsRecognisedInBothLanguages()
    {
        Assert.Equal(CodeReadingMode.Explanation,
            ReadingRequestFactory.Create("x", Preferences(mode: "Explicación"), null).CodeMode);
        Assert.Equal(CodeReadingMode.Explanation,
            ReadingRequestFactory.Create("x", Preferences(mode: "Explanation"), null).CodeMode);
    }

    [Theory]
    [InlineData("Explicación", CodeReadingMode.Explanation)]
    [InlineData("explicación", CodeReadingMode.Explanation)]
    [InlineData("Explanation", CodeReadingMode.Explanation)]
    [InlineData("Técnico", CodeReadingMode.TechnicalFallback)]
    [InlineData("Technical", CodeReadingMode.TechnicalFallback)]
    [InlineData("TechnicalFallback", CodeReadingMode.TechnicalFallback)]
    [InlineData("natural", CodeReadingMode.Natural)]
    [InlineData("no válido", CodeReadingMode.Natural)]
    public void CodeReadingMode_AcceptsEnumNamesAndLocalizedLabels(string mode, CodeReadingMode expected)
    {
        Assert.Equal(expected,
            ReadingRequestFactory.Create("x", Preferences(code: true, mode: mode), null).CodeMode);
    }

    [Theory]
    [InlineData("English", ProcessingCulture.English)]
    [InlineData("english", ProcessingCulture.English)]
    [InlineData("Español", ProcessingCulture.Spanish)]
    [InlineData("Spanish", ProcessingCulture.Spanish)]
    [InlineData("spanish", ProcessingCulture.Spanish)]
    [InlineData("no válido", ProcessingCulture.Spanish)]
    public void Culture_AcceptsEnumNamesAndFallsBackToSpanish(string culture, ProcessingCulture expected)
    {
        Assert.Equal(expected,
            ReadingRequestFactory.Create("x", Preferences(culture: culture), null).TextOptions!.Culture);
    }

    [Fact]
    public void SourceFileNameAndLanguageReachCodeOptions()
    {
        var preferences = Preferences(code: true) with
        {
            SourceFileName = "programa.py",
            ProgrammingLanguage = "python"
        };

        var request = ReadingRequestFactory.Create("print(hola)", preferences, null);

        Assert.Equal("programa.py", request.CodeOptions!.FileName);
        Assert.Equal("python", request.CodeOptions.Language);
    }

    [Fact]
    public void WithoutSourceMetadataCodeOptionsStayUnforced()
    {
        var request = ReadingRequestFactory.Create("x = 1", Preferences(code: true), null);

        Assert.Null(request.CodeOptions!.FileName);
        Assert.Null(request.CodeOptions.Language);
    }

    [Fact]
    public void VolumeAndPitchReachPlayback()
    {
        var preferences = Preferences(rate: 1.5) with { ReadingVolume = 0.6, ReadingPitch = 1.3 };

        var request = ReadingRequestFactory.Create("hola", preferences, null);

        Assert.Equal(1.5, request.Playback!.Rate);
        Assert.Equal(0.6, request.Playback.Volume);
        Assert.Equal(1.3, request.Playback.Pitch);
    }

    [Fact]
    public void SymbolModeReachesCodeOptionsIncludingDisabledSymbols()
    {
        var enabled = ReadingRequestFactory.Create("x = 1",
            Preferences(code: true, symbolMode: "Literal"), null);
        Assert.Equal(Lector.Shared.Enums.SymbolMode.Literal, enabled.CodeOptions!.SymbolMode);

        var disabled = ReadingRequestFactory.Create("x = 1",
            Preferences(code: true, symbols: false), null);
        Assert.Equal(Lector.Shared.Enums.SymbolMode.Verbatim, disabled.CodeOptions!.SymbolMode);
    }
}
