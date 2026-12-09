namespace Lector.Core.CodeAnalysis;

/// <summary>Origen de la evidencia que dio lugar a una detección.</summary>
public enum DetectionSource
{
    None,
    Extension,
    Shebang,
    Keywords,
    Syntax,
    Pattern,
    Context,
    /// <summary>El usuario (o el llamador) forzó el lenguaje explícitamente.</summary>
    Forced
}

/// <summary>
/// Resultado detallado de la detección de lenguaje. <see cref="Confidence"/> no es una
/// probabilidad: es una medida heuristic acotada a [0, 1] construida a partir de
/// evidencias independientes. Nunca se afirma certeza cuando hay un segundo candidato
/// con una puntuación cercana.
/// </summary>
/// <param name="LanguageId">Identificador del lenguaje, o <c>text</c> si no se reconoce.</param>
/// <param name="Confidence">Confianza heuristic acotada a [0, 1].</param>
/// <param name="RunnerUpLanguageId">Segundo candidato cuando existe ambigüedad.</param>
/// <param name="RunnerUpConfidence">Confianza del segundo candidato.</param>
/// <param name="Source">Evidencia dominante.</param>
/// <param name="IsAmbiguous">Indica que dos lenguajes quedaron casi empatados.</param>
public sealed record LanguageDetection(
    string LanguageId,
    double Confidence,
    string? RunnerUpLanguageId = null,
    double RunnerUpConfidence = 0,
    DetectionSource Source = DetectionSource.None,
    bool IsAmbiguous = false)
{
    /// <summary>Texto sin lenguaje reconocido: se lee como prosa normal.</summary>
    public static LanguageDetection Unknown { get; } =
        new("text", 0, Source: DetectionSource.None);

    /// <summary>True cuando se identificó un lenguaje compatible.</summary>
    public bool IsKnown => LanguageId is not ("text" or "unknown");

    /// <summary>
    /// Umbral usado por la integración para decidir si un contenido en modo automático
    /// debe pasar por el analizador de código en lugar del procesador de texto.
    /// </summary>
    public bool IsCodeLike => IsKnown && Confidence >= 0.5;
}
