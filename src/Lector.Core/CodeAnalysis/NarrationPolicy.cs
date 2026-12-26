using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>Política de narración derivada de las opciones del usuario.</summary>
internal sealed record NarrationPolicy(
    bool ReadStrings = true,
    SymbolMode SymbolMode = SymbolMode.Interpret,
    IReadOnlySet<string>? SymbolExceptions = null,
    IdentifierPronunciation IdentifierStyle = IdentifierPronunciation.Natural,
    bool KeepListPunctuation = false)
{
    /// <summary>Única fábrica: evita que cada narrador reconstruya la política a mano.</summary>
    public static NarrationPolicy FromOptions(CodeReadingOptions options) =>
        new(options.ReadStrings, options.SymbolMode, options.SymbolExceptions,
            options.IdentifierStyle);

    /// <summary>Política histórica para expresiones sin opciones del usuario.</summary>
    public static NarrationPolicy Default { get; } = new();
}
