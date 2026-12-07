using Lector.Core.Abstractions;
using Lector.Shared.Models;

namespace Lector.App.Speech;

/// <summary>
/// Sintetizador nativo que produce un búfer de audio reproducible sin servicios remotos.
/// Los adaptadores de Windows y Android implementan este contrato. Vive en la app
/// porque solo lo consumen sus motores de plataforma; el núcleo conserva
/// <see cref="ISpeechEngine"/> como contrato común.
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
