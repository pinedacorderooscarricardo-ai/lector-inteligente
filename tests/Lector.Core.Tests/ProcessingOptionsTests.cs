using System.Reflection;
using System.Runtime.CompilerServices;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

public class ProcessingOptionsTests
{
    public static TheoryData<Type> OptionTypes => new()
    {
        typeof(TextProcessingOptions),
        typeof(SymbolProcessingOptions),
        typeof(NumberProcessingOptions),
        typeof(EmojiProcessingOptions),
        typeof(CodeReadingOptions)
    };

    [Theory]
    [MemberData(nameof(OptionTypes))]
    public void OptionsAreSealedRecordsWithInitOnlyProperties(Type type)
    {
        Assert.True(type.IsSealed, $"{type.Name} debe ser sealed.");
        // El contrato de igualdad solo lo genera el compilador para un record.
        Assert.NotNull(type.GetProperty("EqualityContract",
            BindingFlags.Instance | BindingFlags.NonPublic));

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.NotNull(property.SetMethod);
            Assert.Contains(typeof(IsExternalInit),
                property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers());
        }
    }

    [Fact]
    public void WithCreatesACopyAndPreservesTheOriginal()
    {
        var original = new CodeReadingOptions
        {
            Mode = CodeReadingMode.Natural,
            Culture = ProcessingCulture.Spanish,
            Language = "csharp"
        };

        var changed = original with { Mode = CodeReadingMode.Explanation };

        Assert.Equal(CodeReadingMode.Natural, original.Mode);
        Assert.Equal(CodeReadingMode.Explanation, changed.Mode);
        Assert.Equal("csharp", changed.Language);
        Assert.Equal(ProcessingCulture.Spanish, changed.Culture);
    }

    [Fact]
    public void WithPreservesTextProcessingValues()
    {
        var original = new TextProcessingOptions
        {
            SymbolMode = SymbolMode.Interpret,
            EmojiMode = EmojiMode.Interpret,
            PreserveParagraphPauses = true
        };

        var changed = original with { EmojiMode = EmojiMode.Omit };

        Assert.Equal(EmojiMode.Interpret, original.EmojiMode);
        Assert.Equal(EmojiMode.Omit, changed.EmojiMode);
        Assert.Equal(SymbolMode.Interpret, changed.SymbolMode);
        Assert.True(changed.PreserveParagraphPauses);
    }
}
