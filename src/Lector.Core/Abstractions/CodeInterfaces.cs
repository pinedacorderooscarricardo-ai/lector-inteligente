using Lector.Core.CodeAnalysis;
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

    /// <summary>Detección con confianza y candidato alternativo.</summary>
    LanguageDetection DetectLanguageDetailed(string source, string? fileName = null) =>
        LanguageDetector.DetectDetailed(source, fileName);

    /// <summary>Lectura asíncrona: el análisis de documentos extensos no bloquea la interfaz.</summary>
    Task<CodeReadingResult> ReadAsync(string source, CodeReadingOptions? options = null,
        CancellationToken ct = default) => Task.FromResult(Read(source, options));
}

/// <summary>Resultado de interpretar un fragmento de código.</summary>
public sealed record CodeReadingResult(
    string Narration,
    string DetectedLanguage,
    IReadOnlyList<CodeStatement> Statements,
    IReadOnlyList<ProcessingNote> Notes,
    LanguageDetection? Detection = null);

/// <summary>Una instrucción o estructura interpretada.</summary>
public sealed record CodeStatement(
    int Line,
    string Original,
    string Natural,
    string Explanation,
    string Kind,
    bool WasFallback = false,
    int Depth = 0,
    string? CommentTail = null);

/// <summary>Analizador de un lenguaje concreto. Implementaciones en infraestructura o núcleo.</summary>
public interface ICodeAnalyzer
{
    string LanguageId { get; }
    bool CanAnalyze(string source);
    IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options);
}
