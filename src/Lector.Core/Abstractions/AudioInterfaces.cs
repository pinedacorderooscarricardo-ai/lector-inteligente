using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>
/// Salida de audio independiente de plataforma. Expone posición para poder pausar y
/// reanudar sin perder el punto exacto de reproducción (FASE 3).
/// </summary>
public interface IAudioOutput : IAsyncDisposable
{
    bool IsPlaying { get; }

    /// <summary>Posición actual en el fragmento en reproducción.</summary>
    TimeSpan Position { get; }

    /// <summary>Duración conocida del fragmento, o <see cref="TimeSpan.Zero"/> si se desconoce.</summary>
    TimeSpan Duration { get; }

    /// <summary>Reproduce un stream de audio hasta el final o hasta la cancelación.</summary>
    Task PlayAsync(Stream audio, CancellationToken ct = default);

    /// <summary>Pausa manteniendo el stream y la posición actual.</summary>
    Task PauseAsync(CancellationToken ct = default);

    Task ResumeAsync(CancellationToken ct = default);

    /// <summary>Detiene y libera el recurso de audio. No destruye streams gestionados por el llamador.</summary>
    Task StopAsync(CancellationToken ct = default);
}

/// <summary>
/// Sintetizador nativo que produce un búfer de audio reproducible sin servicios remotos.
/// Los adaptadores de Windows y Android implementan este contrato.
/// </summary>
public interface IPlatformAudioSynthesizer
{
    /// <summary>Plataforma real del adaptador (por ejemplo, "Android" o "Windows").</summary>
    string Platform { get; }

    /// <summary>
    /// Capacidad de red del motor. La disponibilidad offline de una voz concreta se
    /// determina con una síntesis de prueba, nunca solo con este valor.
    /// </summary>
    bool RequiresInternet { get; }

    /// <summary>Voz aplicada actualmente en el adaptador nativo.</summary>
    string? CurrentVoiceId { get; }

    /// <summary>
    /// Volumen solicitado. En Android el motor no puede aplicarlo al búfer y la
    /// salida de audio lo lee de aquí; en Windows se aplica al propio stream.
    /// </summary>
    double Volume { get; }

    /// <summary>Genera audio en memoria (o en un archivo temporal acotado) para el fragmento.</summary>
    Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default);

    /// <summary>Reproduce directamente, usado solo como fallback cuando no hay salida de audio.</summary>
    Task SpeakAsync(SpeechRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default);
    Task SelectVoiceAsync(string voiceId, CancellationToken ct = default);
    void SetRate(double rate);
    void SetVolume(double volume);
    void SetPitch(double pitch);
    void Stop();
}
