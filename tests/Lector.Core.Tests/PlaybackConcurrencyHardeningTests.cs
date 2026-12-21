using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE 4/6: carreras deterministas que las suites por ruta individual no cubren:
/// dos paradas simultáneas (un solo terminal), liberación concurrente mientras
/// se reproduce, pausa+reanudación+parada a la vez y liberación del motor directo
/// a mitad de una locución. La sincronización es siempre por compuertas
/// (TaskCompletionSource/token); los plazos solo convierten un interbloqueo en
/// un fallo con diagnóstico.
/// </summary>
public class PlaybackConcurrencyHardeningTests
{
    private static readonly TimeSpan Timeout = SkipTestKit.Timeout;

    private static Task HoldUntilCanceled(CancellationToken ct) =>
        Task.Delay(System.Threading.Timeout.Infinite, ct);

    [Fact]
    public async Task Buffered_DobleStopConcurrente_PublicaUnUnicoTerminal()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (_, _, ct) => HoldUntilCanceled(ct)
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D", PrefetchFragments: 2));
        await output.WaitForPlayStartedAsync(1);
        await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        // Dos caminos de cierre compitiendo (p. ej. UI y worker): el terminal se
        // publica una sola vez y ambos terminan sin excepción.
        await Task.WhenAll(Task.Run(() => playback.StopAsync()), Task.Run(() => playback.StopAsync()))
            .WaitAsync(Timeout);

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.Single(recorder.Snapshot(), s => s.State == PlaybackState.Stopped);
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
    }

    [Fact]
    public async Task Buffered_DisposeConcurrenteDuranteLaReproduccion_LiberaTodoUnaSolaVez()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (_, _, ct) => HoldUntilCanceled(ct)
        };
        var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        var playing = playback.PlayAsync(new PlaybackRequest("A|B|C", PrefetchFragments: 2));
        await output.WaitForPlayStartedAsync(1);

        var first = playback.DisposeAsync().AsTask();
        var second = playback.DisposeAsync().AsTask();
        await Task.WhenAll(first, second).WaitAsync(Timeout);
        await playing.WaitAsync(Timeout);

        Assert.Equal(PlaybackState.Stopped, playback.State);
        // Todos los búferes creados (incluidos los pregenerados) quedaron liberados.
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
        await playback.DisposeAsync(); // idempotente
    }

    [Fact]
    public async Task Buffered_PausaReanudacionYStopConcurrentes_NoReproduceTrasElTerminal()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);
        var states = new List<PlaybackState>();
        EventHandler<PlaybackStatus> observe = (_, status) =>
        {
            lock (states) states.Add(status.State);
        };
        playback.StatusChanged += observe;

        try
        {
            await playback.PlayAsync(new PlaybackRequest("A|B|C|D", PrefetchFragments: 2));
            await output.WaitForPlayStartedAsync(1);
            await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

            await Task.WhenAll(
                Task.Run(() => playback.PauseAsync()),
                Task.Run(() => playback.ResumeAsync()),
                Task.Run(() => playback.StopAsync())).WaitAsync(Timeout);

            Assert.Equal(PlaybackState.Stopped, playback.State);
            lock (states)
            {
                var stoppedAt = states.IndexOf(PlaybackState.Stopped);
                Assert.True(stoppedAt >= 0, $"Estados observados: {string.Join(",", states)}");
                Assert.DoesNotContain(states.Skip(stoppedAt + 1), s => s == PlaybackState.Playing);
            }
            Assert.Equal(engine.CreatedCount, engine.DisposedCount);
        }
        finally
        {
            playback.StatusChanged -= observe;
        }
    }

    [Fact]
    public async Task Direct_DisposeConcurrenteMientrasHabla_LiberaLaSesionSinSolapar()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new ScriptedDirectEngine
        {
            Gate = (_, _, ct) => HoldUntilCanceled(ct)
        };
        var playback = new DirectSpeechPlaybackEngine(engine, new ParagraphSegmenter(), coordinator);
        var playing = playback.PlayAsync(new PlaybackRequest("A|B|C"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(Timeout);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        await Task.WhenAll(playback.DisposeAsync().AsTask(), playback.DisposeAsync().AsTask())
            .WaitAsync(Timeout);
        await playing.WaitAsync(Timeout);

        Assert.True(PlaybackStateMachine.IsTerminal(playback.State),
            $"Estado final no terminal: {playback.State}.");
        Assert.False(coordinator.IsPlaybackActive(engine.Id),
            "La reserva del motor debe liberarse al liberar el reproductor.");
        // La locución en curso se canceló: arrancó una vez y no llegó a completarse.
        Assert.Single(engine.CallsSnapshot());
        Assert.Empty(engine.CompletedSnapshot());
    }
}
