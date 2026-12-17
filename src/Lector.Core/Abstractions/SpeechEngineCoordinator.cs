using Lector.Shared.Errors;

namespace Lector.Core.Abstractions;

/// <summary>
/// Política de una operación de voz cuando el motor está siendo usado por una
/// reproducción activa.
/// </summary>
public enum SpeechEngineVoiceAccess
{
    /// <summary>
    /// Espera de forma asíncrona a que la reproducción termine antes de tocar el
    /// motor. Es la política del catálogo: comprobar voces nunca interrumpe audio.
    /// </summary>
    WaitForPlayback,

    /// <summary>
    /// Se pospone inmediatamente con <see cref="SpeechEngineBusyException"/>.
    /// Es la política de un cambio de voz o de un perfil: no se modifica la voz
    /// de una lectura en curso ni se deja al usuario esperando a que acabe.
    /// </summary>
    FailIfPlaybackActive
}

/// <summary>
/// Coordina el acceso al sintetizador compartido entre la reproducción y las
/// operaciones del catálogo de voces (enumerar, seleccionar, verificar o aplicar
/// un perfil).
/// </summary>
/// <remarks>
/// La coordinación es por motor (<see cref="ISpeechEngine.Id"/>), no global: dos
/// sintetizadores independientes pueden trabajar a la vez. Una sesión de
/// reproducción mantiene su reserva durante toda la lectura; una comprobación de
/// voz mantiene la suya solo durante la síntesis de prueba y la restauración del
/// estado. Las esperas son siempre asíncronas y cancelables, y cada reserva se
/// libera siempre, incluso si la operación lanza o se cancela.
/// </remarks>
public interface ISpeechEngineCoordinator
{
    /// <summary>Indica si el motor tiene una sesión de reproducción con reserva vigente.</summary>
    bool IsPlaybackActive(string engineId);

    /// <summary>
    /// Reserva el motor para una lectura completa. Espera a que terminen las
    /// operaciones de voz que estén en curso; a partir de ese momento ninguna
    /// comprobación o selección puede tocar el sintetizador.
    /// </summary>
    Task<IDisposable> AcquirePlaybackAsync(string engineId, CancellationToken ct = default);

    /// <summary>
    /// Reserva el motor para una operación de voz. Con
    /// <see cref="SpeechEngineVoiceAccess.WaitForPlayback"/> espera a que acabe la
    /// lectura; con <see cref="SpeechEngineVoiceAccess.FailIfPlaybackActive"/> la
    /// pospone si hay una lectura activa.
    /// </summary>
    Task<IDisposable> AcquireVoiceOperationAsync(string engineId,
        SpeechEngineVoiceAccess access = SpeechEngineVoiceAccess.WaitForPlayback,
        CancellationToken ct = default);
}
