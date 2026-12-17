using Lector.Core.Abstractions;
using Lector.Shared.Enums;

namespace Lector.Presentation.Coordination;

/// <summary>
/// Traduce el estado real del reproductor a la presentación del botón único y
/// concentra la acción pausar/reanudar/iniciar. La UI no deduce estados por su cuenta.
/// </summary>
public sealed class PlaybackPresentationCoordinator
{
    private readonly ISpeechPlaybackEngine _playback;

    public PlaybackPresentationCoordinator(ISpeechPlaybackEngine playback)
    {
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
    }

    /// <summary>Estados en los que la lectura está sonando o preparándose (fuente única de este criterio).</summary>
    public static bool IsPlayingState(PlaybackState state) => state is PlaybackState.Playing
        or PlaybackState.Buffering or PlaybackState.Preparing or PlaybackState.Initializing;

    /// <summary>
    /// Verdadero si hay una petición capturada (sonando, pausada o deteniéndose):
    /// cambiar voz o perfil en ese momento no afectaría al audio ya comprometido.
    /// </summary>
    public static bool IsActiveState(PlaybackState state) => IsPlayingState(state)
        || state is PlaybackState.Paused or PlaybackState.Stopping;

    /// <summary>Estados en los que la lectura está sonando o preparándose.</summary>
    public bool IsPlaying => IsPlayingState(_playback.State);

    /// <summary>Verdadero entre pausa y detención inminente: la petición conserva su voz.</summary>
    public bool IsPaused => _playback.State == PlaybackState.Paused;

    public bool HoldsVoice => IsActiveState(_playback.State);

    public string Glyph => IsPlaying ? "❚❚" : "▶";

    public string Label => IsPlaying
        ? "Pausar lectura"
        : _playback.State == PlaybackState.Paused ? "Reanudar lectura" : "Leer en voz alta";

    /// <summary>Etiqueta explícita del botón principal, comprensible sin iconos.</summary>
    public string Text => IsPlaying
        ? "❚❚  Pausar"
        : _playback.State == PlaybackState.Paused ? "▶  Reanudar" : "▶  Reproducir";

    public string Icon => IsPlaying ? "pause.svg" : "play.svg";

    public bool CanToggle(bool hasText) => IsPlaying || _playback.State == PlaybackState.Paused
        || (_playback.State != PlaybackState.Stopping && hasText);

    /// <summary>Pausa, reanuda o inicia la lectura según el estado real del motor.</summary>
    public async Task ToggleAsync(Func<Task> play, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(play);

        if (IsPlaying)
        {
            await _playback.PauseAsync(ct);
            return;
        }

        if (IsPaused)
        {
            await _playback.ResumeAsync(ct);
            return;
        }

        await play();
    }

    /// <summary>Verdadero si hay una lectura activa/pausada en la que saltar tiene sentido.</summary>
    public bool CanSkip => IsPlaying || IsPaused;

    /// <summary>Salta fragmentos desde el actual conservando la petición en curso.</summary>
    public Task SkipAsync(int fragmentDelta, CancellationToken ct = default) =>
        _playback.SkipAsync(fragmentDelta, ct);

    public Task PauseAsync(CancellationToken ct = default) => _playback.PauseAsync(ct);

    public Task ResumeAsync(CancellationToken ct = default) => _playback.ResumeAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _playback.StopAsync(ct);
}
