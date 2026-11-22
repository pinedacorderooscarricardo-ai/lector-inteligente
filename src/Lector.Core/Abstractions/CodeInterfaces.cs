using Lector.Core.Configuration;
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Interpreta código fuente y produce una narración hablada.</summary>
/// <remarks>Nunca ejecuta el código. Solo analiza su texto.</remarks>
public interface ICodeReadingEngine
{
    CodeReadingResult Read(string source, CodeReadingOptions? options = null);

    /// <summary>Detecta el lenguaje probable del fragmento.</summary>
    string DetectLanguage(string source);
}

/// <summary>Resultado de interpretar un fragmento de código.</summary>
public sealed record CodeReadingResult(
    string Narration,
    string DetectedLanguage,
    IReadOnlyList<CodeStatement> Statements,
    IReadOnlyList<ProcessingNote> Notes);

/// <summary>Una instrucción o estructura interpretada.</summary>
public sealed record CodeStatement(
    int Line,
    string Original,
    string Natural,
    string Explanation,
    string Kind,
    bool WasFallback = false,
    int Depth = 0);

/// <summary>Analizador de un lenguaje concreto. Implementaciones en infraestructura o núcleo.</summary>
public interface ICodeAnalyzer
{
    string LanguageId { get; }
    bool CanAnalyze(string source);
    IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options);
}
