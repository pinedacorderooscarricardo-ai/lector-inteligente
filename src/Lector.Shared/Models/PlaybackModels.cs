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
/// <param name="SessionGeneration">
/// Generación de la sesión que emite el estado (0 si aún no hay sesión). Permite a
/// los consumidores distinguir eventos de una sesión antigua que llegan tarde de los
/// de la sesión vigente: un estado con generación menor que la máxima observada
/// pertenece a una sesión ya superada y debe ignorarse.
/// </param>
/// <param name="CurrentParagraph">
/// Índice de párrafo (0-based) del fragmento vigente. Los párrafos vacíos no cuentan.
/// </param>
/// <param name="TotalParagraphs">Número de párrafos con contenido de la lectura.</param>
/// <param name="FragmentStartIndex">
/// Posición de carácter (0-based) del fragmento vigente dentro de
/// <see cref="PlaybackRequest.SpokenText"/>, tal como la reporta el segmentador.
/// </param>
/// <param name="FragmentLength">Longitud en caracteres del fragmento vigente.</param>
/// <remarks>
/// Estrategia de posición: <see cref="CurrentFragment"/> identifica el fragmento
/// lógico, <see cref="CurrentParagraph"/> el párrafo, <see cref="FragmentStartIndex"/>
/// y <see cref="FragmentLength"/> el rango de caracteres en el texto hablado y
/// <see cref="Position"/>/<see cref="Duration"/> la posición dentro del audio del
/// fragmento sintetizado. El estado siempre describe el último fragmento confirmado
/// por el motor.
/// </remarks>
public sealed record PlaybackStatus(
    PlaybackState State,
    int CurrentFragment,
    int TotalFragments,
    double Fraction,
    string? CurrentText,
    string? Message = null,
    TimeSpan Position = default,
    TimeSpan Duration = default,
    long SessionGeneration = 0,
    int CurrentParagraph = 0,
    int TotalParagraphs = 0,
    int FragmentStartIndex = 0,
    int FragmentLength = 0);

/// <summary>Incidencia de procesamiento que no impide continuar.</summary>
public sealed record ProcessingNote(string Code, string Message, int Position = -1);
