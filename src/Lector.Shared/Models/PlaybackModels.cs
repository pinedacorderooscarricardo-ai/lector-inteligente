using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>Progreso de la síntesis o reproducción.</summary>
public sealed record SpeechProgress(
    int FragmentIndex,
    int FragmentCount,
    double Fraction,
    string? CurrentText = null);

/// <summary>Error recuperable o irrecuperable de un motor de voz.</summary>
public sealed record SpeechError(
    string EngineId,
    string Message,
    bool IsRecoverable,
    Exception? Exception = null);

/// <summary>Estado observable de la reproducción continua.</summary>
public sealed record PlaybackStatus(
    PlaybackState State,
    int CurrentFragment,
    int TotalFragments,
    double Fraction,
    string? CurrentText,
    string? Message = null,
    TimeSpan Position = default,
    TimeSpan Duration = default);

/// <summary>Incidencia de procesamiento que no impide continuar.</summary>
public sealed record ProcessingNote(string Code, string Message, int Position = -1);
