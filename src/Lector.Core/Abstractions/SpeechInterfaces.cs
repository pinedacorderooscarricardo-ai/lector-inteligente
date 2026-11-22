using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Contrato independiente de plataforma para sintetizar voz.</summary>
/// <remarks>Las implementaciones pueden sustituirse sin tocar TextProcessor ni CodeReadingEngine.</remarks>
public interface ISpeechEngine : IAsyncDisposable
{
    string Id { get; }
    string DisplayName { get; }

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
