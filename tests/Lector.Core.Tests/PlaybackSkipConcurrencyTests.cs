using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE D/E y regresiones: concurrencia, saltos rápidos, cancelación, cambio de
/// voz, finalización inesperada, liberación de sesión e integridad de la cola.
/// Toda la sincronización usa TaskCompletionSource y CancellationToken; los
/// tiempos máximos solo convierten un interbloqueo en fallo.
/// </summary>
public class PlaybackSkipConcurrencyTests
{
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    [Fact]
    public async Task Buffered_RapidConcurrentSkips_LastValidRequestWins_AndStaleSessionNeverPlays()
    {
        var engine = new ScriptedSpeechEngine
        {
            // La segunda síntesis de B corresponde ya a la sesión intermedia del
            // primer salto: queda retenida hasta que el salto siguiente la cancele.
            Gate = (text, occurrence, ct) =>
                text == "B" && occurrence >= 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E"));
        await output.WaitForPlayStartedAsync(1);
        await engine.WaitForStreamCreatedAsync("B").WaitAsync(SkipTestKit.Timeout);
        var initial = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        // Dos solicitudes emitidas sin esperar la primera: la compuerta de sesión
        // las serializa y la última (B+3 = E) determina el destino final.
        var firstSkip = playback.SkipAsync(1);
        var secondSkip = playback.SkipAsync(3);
        await Task.WhenAll(firstSkip, secondSkip).WaitAsync(SkipTestKit.Timeout);

        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.Equal(new[] { "WAV:A", "WAV:E" }, output.PlayedSnapshot());
        Assert.True(completed.SessionGeneration > initial.SessionGeneration);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration)
            .ToArray();
        var firstFinalPlaying = finalStatuses.First(s => s.State == PlaybackState.Playing);
        Assert.Equal(4, firstFinalPlaying.CurrentFragment);
        Assert.Equal("E", firstFinalPlaying.CurrentText);
        Assert.Equal(8, firstFinalPlaying.FragmentStartIndex);
        Assert.Equal(1, firstFinalPlaying.FragmentLength);
        Assert.Equal(4, firstFinalPlaying.CurrentParagraph);
        Assert.Equal(5, firstFinalPlaying.TotalParagraphs);
        Assert.DoesNotContain(finalStatuses,
            s => s.State == PlaybackState.Playing && s.CurrentFragment < 4);

        // La síntesis de B de la sesión intermedia recibió cancelación y su
        // resultado tardío (si llegó a existir) no se reprodujo.
        var bCalls = engine.CallsSnapshot().Where(c => c.Text == "B").ToArray();
        Assert.True(bCalls.Length >= 2);
        Assert.All(bCalls, call => Assert.True(call.Token.IsCancellationRequested));
        Assert.Single(engine.CreatedTextsSnapshot(), t => t == "B");
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
    }

    [Fact]
    public async Task Buffered_StaleLateSynthesis_IsDisposedAndCannotOverwriteDestination()
    {
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedSpeechEngine
        {
            // B ignora deliberadamente el token: simula un proveedor que devuelve
            // audio cuando ya nadie lo espera.
            Gate = (text, occurrence, _) =>
                text == "B" && occurrence == 1 ? releaseOld.Task : Task.CompletedTask
        };
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        await engine.WaitForSynthesisStartAsync("B").WaitAsync(SkipTestKit.Timeout);
        var oldGen = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;

        var skipTask = playback.SkipAsync(2);
        // El salto espera a que el pipeline antiguo termine; la síntesis vieja
        // sigue pendiente hasta que el proveedor lento responde.
        Assert.False(skipTask.IsCompleted);
        releaseOld.TrySetResult();
        await skipTask.WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
        Assert.DoesNotContain("WAV:B", output.PlayedSnapshot());
        Assert.Single(engine.CreatedTextsSnapshot(), t => t == "B");
        Assert.Single(engine.DisposedTextsSnapshot(), t => t == "B");
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);

        var finalStatuses = recorder.Snapshot().Where(s => s.SessionGeneration > oldGen).ToArray();
        var firstPlaying = finalStatuses.First(s => s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal("C", firstPlaying.CurrentText);
        Assert.Equal(4, firstPlaying.FragmentStartIndex);
        Assert.DoesNotContain(finalStatuses, s => s.State == PlaybackState.Playing && s.CurrentText == "B");

        var calls = engine.CallsSnapshot();
        Assert.True(calls.Single(c => c.Text == "B").Token.IsCancellationRequested);
        Assert.All(calls.Where(c => c.Text is "C" or "D"),
            c => Assert.False(c.Token.IsCancellationRequested));
    }

    [Fact]
    public async Task Buffered_CanceledSkipWaitingForSessionGate_DoesNotAlterSession()
    {
        var pauseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask,
            PauseGate = ct => pauseGate.Task.WaitAsync(ct)
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C"));
        await output.WaitForPlayStartedAsync(1);
        var playing = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        // La pausa física retenida mantiene tomada la compuerta de sesión.
        var pauseTask = playback.PauseAsync();
        using var cts = new CancellationTokenSource();
        var skipTask = playback.SkipAsync(1, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => skipTask.WaitAsync(SkipTestKit.Timeout));

        pauseGate.TrySetResult();
        await pauseTask.WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(playing.SessionGeneration, paused.SessionGeneration);
        Assert.Equal(0, paused.CurrentFragment);
        Assert.Equal("A", paused.CurrentText);
        Assert.Equal(new[] { "WAV:A" }, output.PlayedSnapshot());
        Assert.DoesNotContain(recorder.Snapshot(), s => s.CurrentText is "B" or "C");

        // El salto cancelado no dejó la compuerta tomada ni impidió saltar después.
        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C" }, output.PlayedSnapshot());
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > paused.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, restarted.CurrentFragment);
        Assert.Equal("B", restarted.CurrentText);
    }

    [Fact]
    public async Task Buffered_OppositeDirectionSkips_LastRequestWins_WithNoCrossSessionDuplicates()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call <= 3 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeOffsetSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E|F"));
        await output.WaitForPlayStartedAsync(1);
        var genA = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingB = await recorder.WaitAsync(s =>
            s.SessionGeneration > genA && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);

        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(3);
        var playingD = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(3, playingD.CurrentFragment);
        Assert.Equal("D", playingD.CurrentText);

        // Último salto en dirección opuesta: desde D (3) retrocede 1 hasta C (2).
        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > playingD.SessionGeneration);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:D", "WAV:C", "WAV:D", "WAV:E", "WAV:F" },
            output.PlayedSnapshot());

        var statuses = recorder.Snapshot();
        for (var i = 1; i < statuses.Length; i++)
            Assert.True(statuses[i].SessionGeneration >= statuses[i - 1].SessionGeneration,
                "Las generaciones de estado nunca retroceden.");

        var byGeneration = statuses
            .Where(s => s.State == PlaybackState.Playing)
            .GroupBy(s => s.SessionGeneration)
            .OrderBy(g => g.Key)
            .ToArray();
        Assert.Equal(4, byGeneration.Length);
        Assert.Equal(new[] { 0 }, byGeneration[0].Select(s => s.CurrentFragment).ToArray());
        Assert.Equal(new[] { 1 }, byGeneration[1].Select(s => s.CurrentFragment).ToArray());
        Assert.Equal(new[] { 3 }, byGeneration[2].Select(s => s.CurrentFragment).ToArray());
        Assert.Equal(new[] { 2, 3, 4, 5 }, byGeneration[3].Select(s => s.CurrentFragment).ToArray());
        foreach (var group in byGeneration)
            Assert.Equal(group.Count(), group.Select(s => s.CurrentFragment).Distinct().Count());
        Assert.Contains(statuses, s =>
            s.SessionGeneration == completed.SessionGeneration && s.State == PlaybackState.Completed);
    }

    [Fact]
    public async Task Buffered_SkipWhileVoiceChangeRequested_CoordinateWithoutDeadlockOrStaleLease()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new ScriptedSpeechEngine { Id = "voice-skip-engine" };
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter(),
            coordinator);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C"));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        Assert.True(coordinator.IsPlaybackActive(engine.Id));

        // Un cambio de voz inmediato se pospone mientras la lectura conserva el motor.
        await Assert.ThrowsAsync<SpeechEngineBusyException>(() =>
            coordinator.AcquireVoiceOperationAsync(engine.Id, SpeechEngineVoiceAccess.FailIfPlaybackActive));

        // Una operación de voz en espera y un salto compiten por la reserva: el
        // salto no debe quedar bloqueado ni dejar la reserva huérfana.
        var voiceWait = coordinator.AcquireVoiceOperationAsync(engine.Id, SpeechEngineVoiceAccess.WaitForPlayback);
        Assert.False(voiceWait.IsCompleted);
        var skipTask = playback.SkipAsync(1);
        var voiceLease = await voiceWait.WaitAsync(SkipTestKit.Timeout);
        voiceLease.Dispose();
        await skipTask.WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C" }, output.PlayedSnapshot());
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, restarted.CurrentFragment);
        Assert.Equal("B", restarted.CurrentText);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        using var after = await coordinator
            .AcquireVoiceOperationAsync(engine.Id, SpeechEngineVoiceAccess.FailIfPlaybackActive)
            .WaitAsync(SkipTestKit.Timeout);
        Assert.NotNull(after);
    }

    [Fact]
    public async Task Buffered_SkipAfterFailureOrCompletion_IsNoOp_AndLeavesNoActiveLease()
    {
        var coordinator = new SpeechEngineCoordinator();
        var engine = new ScriptedSpeechEngine { Id = "failure-skip-engine" };
        var output = new GatedAudioOutput
        {
            PlayFailure = (call, _) => call == 1 ? new InvalidOperationException("fallo de salida simulado") : null
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter(),
            coordinator);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C"));
        var failed = await recorder.WaitForStateAsync(PlaybackState.Error);
        // La reserva se libera en el finally del pipeline: adquirirla y soltarla
        // espera de forma determinista a que esa liberación haya ocurrido.
        using (var probe = await coordinator.AcquirePlaybackAsync(engine.Id).WaitAsync(SkipTestKit.Timeout))
            Assert.NotNull(probe);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));

        var failedGen = playback.CurrentStatus.SessionGeneration;
        var statusCount = recorder.Snapshot().Length;
        var played = output.PlayedSnapshot().Length;
        var calls = engine.CallsSnapshot().Length;

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(PlaybackState.Error, playback.State);
        Assert.Equal(failedGen, playback.CurrentStatus.SessionGeneration);
        Assert.Equal(statusCount, recorder.Snapshot().Length);
        Assert.Equal(played, output.PlayedSnapshot().Length);
        Assert.Equal(calls, engine.CallsSnapshot().Length);
        Assert.True(failed.SessionGeneration > 0);

        // Finalización natural: los saltos posteriores tampoco reabren la sesión.
        var cleanEngine = new ScriptedSpeechEngine();
        var cleanOutput = new GatedAudioOutput();
        await using var cleanPlayback = new SpeechPlaybackEngine(cleanEngine, cleanOutput,
            new LegacyPipeSegmenter());
        using var cleanRecorder = new StatusRecorder(cleanPlayback);
        await cleanPlayback.PlayAsync(new PlaybackRequest("A|B"));
        var completed = await cleanRecorder.WaitForStateAsync(PlaybackState.Completed);
        var completedStatuses = cleanRecorder.Snapshot().Length;

        await cleanPlayback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await cleanPlayback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(PlaybackState.Completed, cleanPlayback.State);
        Assert.Equal(completed.SessionGeneration, cleanPlayback.CurrentStatus.SessionGeneration);
        Assert.Equal(completedStatuses, cleanRecorder.Snapshot().Length);
        Assert.Equal(new[] { "WAV:A", "WAV:B" }, cleanOutput.PlayedSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipWhileSessionIsReleasing_DoesNotReactivateStoppedSession()
    {
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SpeechEngineCoordinator();
        var engine = new ScriptedSpeechEngine
        {
            Id = "release-skip-engine",
            Gate = (text, occurrence, _) =>
                text == "B" && occurrence == 1 ? releaseOld.Task : Task.CompletedTask
        };
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter(),
            coordinator);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C"));
        await output.WaitForPlayStartedAsync(1);
        await engine.WaitForSynthesisStartAsync("B").WaitAsync(SkipTestKit.Timeout);
        var playing = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        var stopTask = playback.StopAsync();
        var skipTask = playback.SkipAsync(1);
        Assert.False(skipTask.IsCompleted);
        releaseOld.TrySetResult();
        await stopTask.WaitAsync(SkipTestKit.Timeout);
        await skipTask.WaitAsync(SkipTestKit.Timeout);

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.Equal(new[] { "WAV:A" }, output.PlayedSnapshot());
        var statuses = recorder.Snapshot();
        var last = statuses[^1];
        Assert.Equal(PlaybackState.Stopped, last.State);
        Assert.Equal(playing.SessionGeneration, last.SessionGeneration);
        Assert.DoesNotContain(engine.CallsSnapshot(), c => c.Text == "C");
        Assert.DoesNotContain(statuses, s =>
            s.SessionGeneration > playing.SessionGeneration || s.State == PlaybackState.Playing &&
            s.CurrentFragment > 0);
        Assert.False(coordinator.IsPlaybackActive(engine.Id));
    }

    [Fact]
    public async Task Direct_RapidSkips_LastRequestWins_AndCanceledSpeakNeverRevives()
    {
        var engine = new ScriptedDirectEngine
        {
            Gate = (text, occurrence, ct) =>
                (text is "A" or "B") && occurrence >= 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(SkipTestKit.Timeout);
        var genA = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;

        // Primer salto a B (retenido en SpeakAsync); antes de que B termine se
        // emite el segundo salto, que fija D (B+2) como destino final.
        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await engine.WaitForSpeakStartAsync("B").WaitAsync(SkipTestKit.Timeout);
        var playingB = await recorder.WaitAsync(s =>
            s.SessionGeneration > genA && s.State == PlaybackState.Playing && s.CurrentText == "B");
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > genA);
        Assert.Equal(1, playingB.CurrentFragment);
        Assert.Equal(2, playingB.FragmentStartIndex);
        Assert.True(completed.SessionGeneration > playingB.SessionGeneration);

        Assert.Equal(new[] { "D" }, engine.CompletedSnapshot().Select(c => c.Text).ToArray());
        var calls = engine.CallsSnapshot();
        Assert.Equal(new[] { "A", "B", "D" }, calls.Select(c => c.Text).ToArray());
        Assert.True(calls.Single(c => c.Text == "A").Token.IsCancellationRequested);
        Assert.True(calls.Single(c => c.Text == "B").Token.IsCancellationRequested);
        Assert.False(calls.Single(c => c.Text == "D").Token.IsCancellationRequested);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration)
            .ToArray();
        var finalPlaying = finalStatuses.Where(s => s.State == PlaybackState.Playing).ToArray();
        var lastPlaying = Assert.Single(finalPlaying);
        Assert.Equal(3, lastPlaying.CurrentFragment);
        Assert.Equal("D", lastPlaying.CurrentText);
        Assert.Equal(6, lastPlaying.FragmentStartIndex);
        Assert.Equal(1, lastPlaying.FragmentLength);
        Assert.Equal(3, lastPlaying.CurrentParagraph);
        Assert.Equal(4, lastPlaying.TotalParagraphs);
    }

    /// <summary>Segmentador con offsets reales para textos con separador '|'.</summary>
    private sealed class PipeOffsetSegmenter : ITextSegmenter
    {
        public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
        {
            var parts = text.Split('|');
            var result = new List<TextSegment>(parts.Length);
            var start = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                result.Add(new TextSegment(parts[i], start, parts[i].Length, i, parts.Length));
                start += parts[i].Length + 1;
            }
            return result;
        }
    }
}
