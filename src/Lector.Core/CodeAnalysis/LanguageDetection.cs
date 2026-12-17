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
    /// Confianza suficiente para tratar el contenido como código en modo
    /// automático. Es el umbral que permite NO clasificar: por debajo de la
    /// evidencia mínima el detector devuelve <see cref="Unknown"/> («text»,
    /// <see cref="IsKnown"/> = false) y entre 0.12 y 0.5 puede nombrar un
    /// lenguaje sin que la integración lo dé por código. Una detección
    /// ambigua (<see cref="IsAmbiguous"/>) aun así puede ser «code-like»:
    /// se lee como el candidato principal, pero queda marcada como dudosa
    /// con su segundo candidato en <see cref="RunnerUpLanguageId"/>.
    /// </summary>
    public bool IsCodeLike => IsKnown && Confidence >= 0.5;
}
