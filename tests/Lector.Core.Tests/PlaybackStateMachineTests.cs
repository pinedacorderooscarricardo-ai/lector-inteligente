using Lector.Core.Speech;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Tabla completa de la máquina de estados de la reproducción: cada par
/// (estado actual, destino) se contrasta con el contrato documentado, además de
/// la aislamiento por generación, el cierre terminal único y los cierres
/// atómicos. Es una prueba de caracterización: cualquier cambio de la tabla debe
/// ser deliberado y actualizar este archivo.
/// </summary>
public class PlaybackStateMachineTests
{
    private static readonly Dictionary<PlaybackState, PlaybackState[]> ValidTransitions = new()
    {
        [PlaybackState.Idle] = [PlaybackState.Initializing],
        [PlaybackState.Initializing] = [PlaybackState.Preparing, PlaybackState.Buffering,
            PlaybackState.Stopping, PlaybackState.Error, PlaybackState.Failed],
        [PlaybackState.Preparing] = [PlaybackState.Buffering, PlaybackState.Playing,
            PlaybackState.Paused, PlaybackState.Stopping, PlaybackState.Error, PlaybackState.Failed],
        [PlaybackState.Buffering] = [PlaybackState.Playing, PlaybackState.Paused,
            PlaybackState.Stopping, PlaybackState.Error, PlaybackState.Failed],
        [PlaybackState.Playing] = [PlaybackState.Buffering, PlaybackState.Paused,
            PlaybackState.Stopping, PlaybackState.Completed, PlaybackState.Error, PlaybackState.Failed],
        [PlaybackState.Paused] = [PlaybackState.Playing, PlaybackState.Stopping,
            PlaybackState.Error, PlaybackState.Failed],
        [PlaybackState.Stopping] = [PlaybackState.Stopped, PlaybackState.Error,
            PlaybackState.Failed, PlaybackState.Idle],
        [PlaybackState.Stopped] = [PlaybackState.Initializing, PlaybackState.Idle],
        [PlaybackState.Completed] = [PlaybackState.Initializing, PlaybackState.Idle],
        [PlaybackState.Error] = [PlaybackState.Initializing, PlaybackState.Idle],
        [PlaybackState.Failed] = [PlaybackState.Initializing, PlaybackState.Idle]
    };

    [Fact]
    public void TablaCompletaDeTransiciones()
    {
        foreach (var desde in Enum.GetValues<PlaybackState>())
        {
            foreach (var hacia in Enum.GetValues<PlaybackState>())
            {
                var (machine, generation) = Reach(desde);
                var esperado = desde == hacia || ValidTransitions[desde].Contains(hacia);

                var resultado = machine.TryTransition(generation, hacia);

                Assert.True(esperado == resultado,
                    $"{desde} -> {hacia}: esperado {esperado}, obtenido {resultado}.");
                Assert.Equal(esperado ? hacia : desde, machine.State);
            }
        }
    }

    [Fact]
    public void GeneracionAntigua_NoAlteraLaSesionVigente()
    {
        var machine = new PlaybackStateMachine();
        Assert.True(machine.TryBegin(out var primera));
        Assert.True(machine.TryTransition(primera, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(primera, PlaybackState.Playing));
        Assert.True(machine.TryTransition(primera, PlaybackState.Stopping));
        Assert.True(machine.TryCompleteStop(primera));

        Assert.True(machine.TryBegin(out var segunda));
        Assert.True(segunda > primera);
        Assert.False(machine.TryTransition(primera, PlaybackState.Playing));
        Assert.False(machine.TryBeginStop(primera));
        Assert.False(machine.TryCompleteStop(primera));
        Assert.False(machine.TryFinish(primera, PlaybackState.Completed));
        Assert.Equal(PlaybackState.Initializing, machine.State);
        Assert.Equal(segunda, machine.Generation);
        // Una consulta con generación antigua no expone el estado de la nueva sesión.
        Assert.Equal(PlaybackState.Idle, machine.StateOf(primera));
        Assert.Equal(PlaybackState.Initializing, machine.StateOf(segunda));
    }

    [Fact]
    public void TryBegin_SoloDesdeIdleOTerminal_YNoCoexistenDosLecturas()
    {
        foreach (var terminal in new[]
                 {
                     PlaybackState.Stopped, PlaybackState.Completed, PlaybackState.Error,
                     PlaybackState.Failed
                 })
        {
            var (machine, _) = Reach(terminal);
            var generacion = machine.Generation;
            Assert.True(machine.TryBegin(out var nueva));
            Assert.True(nueva > generacion);
            Assert.Equal(PlaybackState.Initializing, machine.State);
        }

        foreach (var activo in new[]
                 {
                     PlaybackState.Initializing, PlaybackState.Preparing, PlaybackState.Buffering,
                     PlaybackState.Playing, PlaybackState.Paused, PlaybackState.Stopping
                 })
        {
            var (machine, generacion) = Reach(activo);
            Assert.False(machine.TryBegin(out var rechazada));
            Assert.Equal(generacion, rechazada);
            Assert.Equal(activo, machine.State);
        }
    }

    [Fact]
    public void TryFinish_SoloCierraDesdeEstadosActivosYConDestinoTerminal()
    {
        foreach (var desde in Enum.GetValues<PlaybackState>())
        {
            foreach (var hacia in Enum.GetValues<PlaybackState>())
            {
                var (machine, generation) = Reach(desde);
                var esTerminal = hacia is PlaybackState.Completed or PlaybackState.Failed or PlaybackState.Error;
                var esActivo = desde is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Buffering;
                // El destino debe ser terminal; después, se acepta si ya era ese estado
                // (idempotente) o si viene de un estado activo.
                var esperado = esTerminal && (desde == hacia || esActivo);

                var resultado = machine.TryFinish(generation, hacia);

                Assert.True(esperado == resultado,
                    $"TryFinish({desde} -> {hacia}): esperado {esperado}, obtenido {resultado}.");
            }
        }
    }

    [Fact]
    public void TryCompleteStop_SoloCompletaUnaDetencionEnCurso()
    {
        foreach (var desde in Enum.GetValues<PlaybackState>())
        {
            var (machine, generation) = Reach(desde);
            var esperado = desde == PlaybackState.Stopping;

            var resultado = machine.TryCompleteStop(generation);

            Assert.True(esperado == resultado, $"TryCompleteStop desde {desde}: {resultado}.");
            Assert.Equal(esperado ? PlaybackState.Stopped : desde, machine.State);
            // Un segundo cierre no republica el terminal.
            Assert.False(machine.TryCompleteStop(generation));
        }
    }

    [Fact]
    public void TryMarkPlaying_NoInvierteUnaPausa_YExigeGeneracionVigente()
    {
        foreach (var desde in Enum.GetValues<PlaybackState>())
        {
            var (machine, generation) = Reach(desde);
            // Solo publica Playing si no hay pausa y la transición es válida
            // (o si ya estaba en Playing).
            var esperado = desde != PlaybackState.Paused &&
                (desde == PlaybackState.Playing ||
                 ValidTransitions[desde].Contains(PlaybackState.Playing));

            var resultado = machine.TryMarkPlaying(generation);

            Assert.True(esperado == resultado, $"TryMarkPlaying desde {desde}: {resultado}.");
            Assert.Equal(esperado ? PlaybackState.Playing : desde, machine.State);
            // Una generación antigua no publica ni altera nada.
            Assert.False(machine.TryMarkPlaying(generation - 1));
            Assert.Equal(esperado ? PlaybackState.Playing : desde, machine.State);
        }
    }

    [Fact]
    public void PredicadosEstaticos_SonCoherentesYExhaustivos()
    {
        foreach (var state in Enum.GetValues<PlaybackState>())
        {
            Assert.False(PlaybackStateMachine.IsActive(state) && PlaybackStateMachine.IsTerminal(state));
            Assert.False(PlaybackStateMachine.IsActive(state) && PlaybackStateMachine.IsIdleOrTerminal(state));
            Assert.Equal(state == PlaybackState.Idle || PlaybackStateMachine.IsTerminal(state),
                PlaybackStateMachine.IsIdleOrTerminal(state));
            Assert.Equal(state is PlaybackState.Failed or PlaybackState.Error,
                PlaybackStateMachine.IsFailure(state));
            Assert.Equal(PlaybackStateMachine.IsTerminal(state) || state == PlaybackState.Idle,
                PlaybackStateMachine.IsIdleOrTerminal(state));
            Assert.False(PlaybackStateMachine.CanPause(state) && PlaybackStateMachine.IsTerminal(state));
        }
    }

    /// <summary>Lleva una máquina nueva al estado pedido por el camino más corto válido.</summary>
    private static (PlaybackStateMachine Machine, long Generation) Reach(PlaybackState target)
    {
        var machine = new PlaybackStateMachine();
        if (target == PlaybackState.Idle)
            return (machine, machine.Generation);

        Assert.True(machine.TryBegin(out var generation));
        var camino = target switch
        {
            PlaybackState.Initializing => Array.Empty<PlaybackState>(),
            PlaybackState.Preparing => [PlaybackState.Preparing],
            PlaybackState.Buffering => [PlaybackState.Buffering],
            PlaybackState.Playing => [PlaybackState.Buffering, PlaybackState.Playing],
            PlaybackState.Paused => [PlaybackState.Buffering, PlaybackState.Playing, PlaybackState.Paused],
            PlaybackState.Stopping => [PlaybackState.Buffering, PlaybackState.Playing, PlaybackState.Stopping],
            PlaybackState.Stopped => [PlaybackState.Buffering, PlaybackState.Playing, PlaybackState.Stopping,
                PlaybackState.Stopped],
            PlaybackState.Completed => [PlaybackState.Buffering, PlaybackState.Playing, PlaybackState.Completed],
            PlaybackState.Error => [PlaybackState.Error],
            PlaybackState.Failed => [PlaybackState.Failed],
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, null)
        };
        foreach (var step in camino)
            Assert.True(machine.TryTransition(generation, step), $"No se pudo alcanzar {target} pasando por {step}.");
        Assert.Equal(target, machine.State);
        return (machine, generation);
    }
}
