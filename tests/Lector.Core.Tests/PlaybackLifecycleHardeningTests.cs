using System.Reflection;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Regresiones de la auditoría del motor de reproducción (2026-12-18): cierre
/// terminal único (sin Stopped duplicado), tolerancia de la cancelación de sesión
/// a callbacks ajenos que lanzan, contrato de cancelación de Pause/Resume en el
/// motor directo y limpieza de referencias cuando la configuración inicial falla.
/// Dobles deterministas; los plazos solo convierten un interbloqueo en fallo.
/// </summary>
public class PlaybackLifecycleHardeningTests
{
    private static readonly TimeSpan Timeout = SkipTestKit.Timeout;

    [Fact]
    public void StateMachine_TryCompleteStopClosesARealStopExactlyOnce()
    {
        var machine = new PlaybackStateMachine();
        Assert.True(machine.TryBegin(out var generation));

        // Sin detención en curso no hay nada que completar.
        Assert.False(machine.TryCompleteStop(generation));
        Assert.Equal(PlaybackState.Initializing, machine.State);

        Assert.True(machine.TryBeginStop(generation));
        Assert.Equal(PlaybackState.Stopping, machine.State);
        Assert.True(machine.TryCompleteStop(generation));
        Assert.Equal(PlaybackState.Stopped, machine.State);

        // Segunda vuelta: TryCompleteStop no repite el cierre (a diferencia de
        // TryTransition a Stopped, que devolvería true con el estado ya terminal).
        Assert.False(machine.TryCompleteStop(generation));

        // Una generación antigua tampoco puede cerrar la sesión vigente.
        Assert.True(machine.TryBegin(out var next));
        Assert.NotEqual(generation, next);
        Assert.False(machine.TryCompleteStop(generation));
        Assert.Equal(PlaybackState.Initializing, machine.State);
    }

    [Fact]
    public void SessionHandle_CancelToleratesAThrowingRegistration()
    {
        using var cts = new CancellationTokenSource();
        using var registration = cts.Token.Register(
            () => throw new InvalidOperationException("callback ajeno"));
        var handle = new PlaybackSessionHandle(1, cts, lease: null);

        // La cancelación es limpieza: el fallo de un callback registrado por otro
        // componente no puede abortar Stop/Dispose con un AggregateException.
        handle.Cancel();
        Assert.True(handle.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Direct_ResumeWithCanceledToken_ThrowsAndKeepsPaused()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedDirectEngine
        {
            Gate = (_, _, _) => release.Task
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(Timeout);
        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => playback.ResumeAsync(canceled.Token));

        // Mismo contrato que el motor con búfer: el resume cancelado no abre la
        // compuerta ni cambia el estado; un intento posterior sí puede reanudar.
        Assert.Equal(PlaybackState.Paused, playback.State);

        release.TrySetResult();
        await playback.ResumeAsync();
        await recorder.WaitForStateAsync(PlaybackState.Completed);
    }

    [Fact]
    public async Task Buffered_ConfigurationFailure_ReleasesSessionReferences()
    {
        var engine = new ScriptedSpeechEngine
        {
            OnSetRate = () => throw new InvalidOperationException("configuración simulada")
        };
        await using var playback = new SpeechPlaybackEngine(
            engine, new GatedAudioOutput(), new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => playback.PlayAsync(new PlaybackRequest("A|B")));

        Assert.Equal(PlaybackState.Error, playback.State);
        // Sin worker que limpie, el fallo de configuración no puede retener el
        // documento ni la petición de la lectura fallida.
        Assert.Null(GetField(playback, "_activeRequest"));
        Assert.Null(GetField(playback, "_activeSegments"));
    }

    [Fact]
    public async Task Direct_ConfigurationFailure_ReleasesSessionReferences()
    {
        var engine = new ScriptedDirectEngine
        {
            OnSetRate = () => throw new InvalidOperationException("configuración simulada")
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => playback.PlayAsync(new PlaybackRequest("A|B")));

        Assert.Equal(PlaybackState.Failed, playback.State);
        Assert.Null(GetField(playback, "_activeRequest"));
        Assert.Null(GetField(playback, "_activeSegments"));
    }

    private static object? GetField(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"No se encontró el campo {name} en {target.GetType().Name}.");
        return field.GetValue(target);
    }
}
