using Lector.Shared.Enums;

namespace Lector.Core.Speech;

/// <summary>
/// Máquina de estados explícita para la reproducción continua. Todas las transiciones
/// están acotadas por una <em>generación</em>: cuando se inicia una lectura nueva se
/// incrementa la generación y cualquier evento tardío de la lectura anterior se
/// descarta sin poder alterar el estado ni publicar progreso.
/// </summary>
/// <remarks>
/// No contiene await ni E/S; es un componente puramente lógico y por tanto
/// comprobable con pruebas deterministas. El motor es el único que la manipula.
/// </remarks>
public sealed class PlaybackStateMachine
{
    private readonly object _sync = new();
    private PlaybackState _state = PlaybackState.Idle;
    private long _generation;

    public PlaybackState State
    {
        get { lock (_sync) return _state; }
    }

    public long Generation
    {
        get { lock (_sync) return _generation; }
    }

    /// <summary>
    /// Inicia una sesión nueva. Solo es posible desde un estado terminal o Idle.
    /// Devuelve <c>false</c> si ya hay una reproducción en curso (evita dos lecturas
    /// incompatibles simultáneas).
    /// </summary>
    public bool TryBegin(out long generation)
    {
        lock (_sync)
        {
            if (!IsIdleOrTerminal(_state))
            {
                generation = _generation;
                return false;
            }

            _generation++;
            generation = _generation;
            _state = PlaybackState.Initializing;
            return true;
        }
    }

    /// <summary>
    /// Intenta una transición. La generación debe coincidir con la sesión vigente,
    /// lo que impide que un fragmento antiguo cambie el estado de una lectura nueva.
    /// </summary>
    public bool TryTransition(long generation, PlaybackState target)
    {
        lock (_sync)
        {
            if (generation != _generation)
                return false;
            if (_state == target)
                return true;
            if (!IsAllowed(_state, target))
                return false;

            _state = target;
            return true;
        }
    }

    /// <summary>Pasa a <see cref="PlaybackState.Stopping"/> desde cualquier estado activo.</summary>
    public bool TryBeginStop(long generation) => TryTransition(generation, PlaybackState.Stopping);

    /// <summary>
    /// Marca la sesión como <see cref="PlaybackState.Playing"/> sin invertir una
    /// pausa: si el estado ya es <see cref="PlaybackState.Paused"/> devuelve
    /// <c>false</c> y no cambia nada. A diferencia de leer el estado y llamar
    /// después a <see cref="TryTransition"/>, la comprobación y la transición son
    /// atómicas frente a una pausa concurrente.
    /// </summary>
    public bool TryMarkPlaying(long generation)
    {
        lock (_sync)
        {
            if (generation != _generation || _state == PlaybackState.Paused)
                return false;
            if (_state == PlaybackState.Playing)
                return true;
            if (!IsAllowed(_state, PlaybackState.Playing))
                return false;

            _state = PlaybackState.Playing;
            return true;
        }
    }

    /// <summary>
    /// Completa la detención solo si de verdad estaba en curso
    /// (<see cref="PlaybackState.Stopping"/> → <see cref="PlaybackState.Stopped"/>).
    /// A diferencia de <c>TryTransition(generation, Stopped)</c>, que devuelve
    /// <c>true</c> si el estado ya era Stopped, aquí un segundo camino de cierre
    /// (worker y <c>StopAsync</c> compitiendo) no puede volver a publicar el estado
    /// terminal: una finalización se notifica exactamente una vez.
    /// </summary>
    public bool TryCompleteStop(long generation)
    {
        lock (_sync)
        {
            if (generation != _generation || _state != PlaybackState.Stopping)
                return false;
            _state = PlaybackState.Stopped;
            return true;
        }
    }

    /// <summary>
    /// Cierre terminal atómico desde un estado activo (Playing/Paused/Buffering).
    /// Existe porque el puente en dos pasos «Paused→Playing→Completed» tiene una
    /// ventana en la que una pausa puede interponerse y dejar el motor en Paused
    /// sin worker tras completar la lectura. Solo debe llamarse cuando el llamador
    /// ya verificó que no queda audio pendiente (o que la lectura falló):
    /// <see cref="TryTransition"/> conserva intacta la tabla general.
    /// </summary>
    public bool TryFinish(long generation, PlaybackState target)
    {
        if (target is not (PlaybackState.Completed or PlaybackState.Failed or PlaybackState.Error))
            return false;

        lock (_sync)
        {
            if (generation != _generation)
                return false;
            if (_state == target)
                return true;
            if (_state is not (PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Buffering))
                return false;

            _state = target;
            return true;
        }
    }

    /// <summary>Devuelve el estado actual solo si pertenece a la generación indicada.</summary>
    public PlaybackState StateOf(long generation)
    {
        lock (_sync)
            return generation == _generation ? _state : PlaybackState.Idle;
    }

    public static bool IsActive(PlaybackState state) => state is
        PlaybackState.Initializing or PlaybackState.Preparing or PlaybackState.Buffering or
        PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping;

    /// <summary>
    /// Error terminal de la reproducción. <see cref="PlaybackState.Failed"/> y
    /// <see cref="PlaybackState.Error"/> son equivalentes semánticos (se conservan
    /// ambos por compatibilidad binaria); todo consumidor debe tratarlos igual.
    /// </summary>
    public static bool IsFailure(PlaybackState state) =>
        state is PlaybackState.Failed or PlaybackState.Error;

    public static bool IsTerminal(PlaybackState state) => state is
        PlaybackState.Stopped or PlaybackState.Completed || IsFailure(state);

    public static bool IsIdleOrTerminal(PlaybackState state) =>
        state == PlaybackState.Idle || IsTerminal(state);

    public static bool CanPause(PlaybackState state) => state is
        PlaybackState.Preparing or PlaybackState.Buffering or PlaybackState.Playing;

    private static bool IsAllowed(PlaybackState current, PlaybackState target) => current switch
    {
        PlaybackState.Idle => target == PlaybackState.Initializing,
        PlaybackState.Initializing => target is PlaybackState.Preparing or PlaybackState.Buffering
            or PlaybackState.Stopping or PlaybackState.Error or PlaybackState.Failed,
        PlaybackState.Preparing => target is PlaybackState.Buffering or PlaybackState.Playing
            or PlaybackState.Paused or PlaybackState.Stopping or PlaybackState.Error or PlaybackState.Failed,
        PlaybackState.Buffering => target is PlaybackState.Playing or PlaybackState.Paused
            or PlaybackState.Stopping or PlaybackState.Error or PlaybackState.Failed,
        PlaybackState.Playing => target is PlaybackState.Buffering or PlaybackState.Paused
            or PlaybackState.Stopping or PlaybackState.Completed or PlaybackState.Error or PlaybackState.Failed,
        PlaybackState.Paused => target is PlaybackState.Playing or PlaybackState.Stopping
            or PlaybackState.Error or PlaybackState.Failed,
        PlaybackState.Stopping => target is PlaybackState.Stopped or PlaybackState.Error
            or PlaybackState.Failed or PlaybackState.Idle,
        PlaybackState.Stopped or PlaybackState.Completed or PlaybackState.Error or PlaybackState.Failed
            => target is PlaybackState.Initializing or PlaybackState.Idle,
        _ => false
    };
}
