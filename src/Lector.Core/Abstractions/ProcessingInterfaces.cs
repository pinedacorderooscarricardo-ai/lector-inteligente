using Lector.Core.Configuration;
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Convierte texto en una representación hablada, respetando puntuación y contexto.</summary>
public interface ITextProcessor
{
    ProcessedText Process(string text, TextProcessingOptions? options = null);
}

/// <summary>Resultado del procesamiento lingüístico de un texto.</summary>
public sealed record ProcessedText(
    string SpokenText,
    IReadOnlyList<ProcessingNote> Notes)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(SpokenText);
}

/// <summary>Transforma símbolos según el modo configurado.</summary>
public interface ISymbolProcessor
{
    string Process(string text, SymbolProcessingOptions? options = null);
}

/// <summary>Convierte números a su forma hablada según contexto e idioma.</summary>
public interface INumberProcessor
{
    string Process(string text, NumberProcessingOptions? options = null);
}

/// <summary>Convierte emojis en descripciones habladas.</summary>
public interface IEmojiProcessor
{
    string Process(string text, EmojiProcessingOptions? options = null);
}
