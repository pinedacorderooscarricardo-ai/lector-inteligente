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
