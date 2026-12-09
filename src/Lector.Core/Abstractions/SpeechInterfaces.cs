using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Contrato independiente de plataforma para sintetizar voz.</summary>
/// <remarks>Las implementaciones pueden sustituirse sin tocar TextProcessor ni CodeReadingEngine.</remarks>
public interface ISpeechEngine : IAsyncDisposable
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>Plataforma real declarada por el motor (por ejemplo, "Android" o "Windows").</summary>
    string Platform { get; }

    /// <summary>
    /// Indica si el motor depende de la red para sintetizar. No sustituye a la
    /// verificación real de cada voz: una voz solo se considera local tras una
    /// síntesis de prueba correcta (FASE 1).
    /// </summary>
    bool RequiresInternet { get; }

    /// <summary>Voz actualmente aplicada al motor; se usa para restaurarla tras una prueba.</summary>
    string? CurrentVoiceId { get; }

    Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default);
    Task SelectVoiceAsync(string voiceId, CancellationToken ct = default);

    /// <summary>
    /// Longitud máxima (en caracteres) que el proveedor acepta en una sola
    /// síntesis. Los motores de reproducción segmentan el texto en
    /// <c>min(MaxFragmentLength, MaxUtteranceLength)</c>, siempre en límites de
    /// palabra. El valor por defecto no impone límite adicional: las
    /// implementaciones que conozcan el límite real de su proveedor deben
    /// declararlo aquí en lugar de fallar o truncar al sintetizar.
    /// </summary>
    int MaxUtteranceLength => int.MaxValue;

    /// <summary>Genera audio para un fragmento. Se usa para la reproducción continua.</summary>
    Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default);

    /// <summary>Reproduce directamente un fragmento corto (usado por adaptadores nativos).</summary>
    Task SpeakAsync(SpeechRequest request, CancellationToken ct = default);

    void SetRate(double rate);
    void SetVolume(double volume);
    void SetPitch(double pitch);
    void Stop();

    event EventHandler<SpeechProgress>? ProgressChanged;
    event EventHandler<SpeechError>? ErrorOccurred;
}

/// <summary>
/// Capacidad opcional de un motor para capturar y restaurar su configuración de síntesis.
/// La usa <c>VoiceManager</c> alrededor de la prueba offline: verificar una voz no debe
/// cambiar la voz, velocidad, tono ni volumen que el usuario estaba usando.
/// No es obligatoria; los motores que no la implementan conservan el contrato anterior.
/// </summary>
public interface ISpeechEngineStateKeeper
{
    SpeechEngineState CaptureState();

    Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default);
}

/// <summary>Configuración observable de un motor antes de una operación temporal.</summary>
public sealed record SpeechEngineState(
    string? VoiceId,
    double Rate,
    double Volume,
    double Pitch);

/// <summary>Reproductor continuo con cola, pregeneración y sincronización de texto.</summary>
public interface ISpeechPlaybackEngine : IAsyncDisposable
{
    PlaybackState State { get; }
    PlaybackStatus CurrentStatus { get; }

    Task PlayAsync(PlaybackRequest request, CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task ResumeAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    event EventHandler<PlaybackStatus>? StatusChanged;
    event EventHandler<SpeechError>? ErrorOccurred;
}

/// <summary>
/// Capacidad opcional de un reproductor para exponer mediciones de su última sesión.
/// No se añade a <see cref="ISpeechPlaybackEngine"/> para no romper implementaciones
/// existentes: los consumidores que quieran métricas consultan esta interfaz.
/// </summary>
public interface IPlaybackMetricsProvider
{
    PlaybackMetrics CurrentMetrics { get; }
}

/// <summary>Solicitud de reproducción continua.</summary>
public sealed record PlaybackRequest(
    string SpokenText,
    string? VoiceId = null,
    double Rate = 1.0,
    double Volume = 1.0,
    double Pitch = 1.0,
    string? Culture = null,
    int MaxFragmentLength = 900,
    int PrefetchFragments = 2);

/// <summary>Segmentador lingüístico: nunca divide palabras ni frases arbitrariamente.</summary>
public interface ITextSegmenter
{
    IReadOnlyList<TextSegment> Segment(string text, int maxLength);
}

/// <summary>Fragmento de texto con posición de origen para sincronización.</summary>
public sealed record TextSegment(
    string Text,
    int StartIndex,
    int Length,
    int FragmentIndex,
    int FragmentCount);
