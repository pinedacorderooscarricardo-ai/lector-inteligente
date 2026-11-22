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

    /// <summary>Devuelve el estado actual solo si pertenece a la generación indicada.</summary>
    public PlaybackState StateOf(long generation)
    {
        lock (_sync)
            return generation == _generation ? _state : PlaybackState.Idle;
    }

    public static bool IsActive(PlaybackState state) => state is
        PlaybackState.Initializing or PlaybackState.Preparing or PlaybackState.Buffering or
        PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping;

    public static bool IsTerminal(PlaybackState state) => state is
        PlaybackState.Stopped or PlaybackState.Completed or PlaybackState.Error or PlaybackState.Failed;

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
