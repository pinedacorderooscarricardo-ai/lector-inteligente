using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE C: saltos hacia adelante y hacia atrás por fragmento y por párrafo en el
/// motor con búfer y en el motor directo, con proveedores simulados. Verifica la
/// posición exacta (fragmento, párrafo y rango de caracteres) y que no se reproduzcan
/// fragmentos anteriores al destino.
/// </summary>
public class PlaybackSkipNavigationTests
{
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    [Fact]
    public async Task Buffered_SkipForward_NextFragment_StartsAtTargetWithoutReplayingPrevious()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        var oldPlaying = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        var oldGen = oldPlaying.SessionGeneration;

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
        Assert.True(completed.SessionGeneration > oldGen);

        var newPlaying = recorder.Snapshot()
            .Where(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing)
            .ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, newPlaying.Select(s => s.CurrentFragment).Distinct().OrderBy(i => i));
        var first = newPlaying[0];
        Assert.Equal(1, first.CurrentFragment);
        Assert.Equal("B", first.CurrentText);
        // Sin metadatos de párrafo, el motor trata cada fragmento como un párrafo.
        Assert.Equal(1, first.CurrentParagraph);
        Assert.Equal(4, first.TotalParagraphs);
        Assert.Equal(2, first.FragmentStartIndex);
        Assert.Equal(1, first.FragmentLength);
        Assert.DoesNotContain(recorder.Snapshot(),
            s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing && s.CurrentFragment < 1);
    }

    [Fact]
    public async Task Buffered_SkipForward_MultiplePositions_LandsExactlyOnTarget()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E"));
        await output.WaitForPlayStartedAsync(1);
        var oldGen = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;

        await playback.SkipAsync(3).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:D", "WAV:E" }, output.PlayedSnapshot());
        var firstNewPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(3, firstNewPlaying.CurrentFragment);
        Assert.Equal("D", firstNewPlaying.CurrentText);
        Assert.Equal(6, firstNewPlaying.FragmentStartIndex);
        Assert.Equal(1, firstNewPlaying.FragmentLength);
    }

    [Fact]
    public async Task Buffered_SkipForward_DuringPause_ResumesFromTarget()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask,
            Duration = TimeSpan.FromSeconds(1)
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        // Posición dentro del fragmento sintetizado informada por la salida.
        output.Position = TimeSpan.FromMilliseconds(250);
        var playing = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        var oldGen = playing.SessionGeneration;

        await playback.PauseAsync().WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(0, paused.CurrentFragment);
        Assert.Equal("A", paused.CurrentText);
        Assert.Equal(TimeSpan.FromMilliseconds(250), paused.Position);
        Assert.Equal(TimeSpan.FromSeconds(1), paused.Duration);

        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
        var newStatuses = recorder.Snapshot().Where(s => s.SessionGeneration > oldGen).ToArray();
        Assert.DoesNotContain(newStatuses, s => s.State == PlaybackState.Paused);
        var firstPlaying = newStatuses.First(s => s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal("C", firstPlaying.CurrentText);
        Assert.Equal(PlaybackState.Completed, playback.State);
    }

    [Fact]
    public async Task Buffered_SkipForward_WhileNextFragmentIsBeingSynthesized_CancelsPendingAndStartsAtTarget()
    {
        var engine = new ScriptedSpeechEngine
        {
            Gate = (text, occurrence, ct) =>
                text == "B" && occurrence == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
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
        var oldGen = playback.CurrentStatus.SessionGeneration;

        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
        Assert.Equal(new[] { "A", "B", "C", "D" }, engine.CallsSnapshot().Select(c => c.Text));
        Assert.True(engine.CallsSnapshot().Single(c => c.Text == "B").Token.IsCancellationRequested,
            "La síntesis pendiente debe recibir la cancelación de su sesión.");
        Assert.False(engine.CallsSnapshot().Single(c => c.Text == "C").Token.IsCancellationRequested);
        Assert.DoesNotContain("B", engine.CreatedTextsSnapshot());
        Assert.Equal(new[] { "A", "C", "D" }, engine.CreatedTextsSnapshot());

        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal("C", firstPlaying.CurrentText);
    }

    [Fact]
    public async Task Buffered_SkipForward_WithQueuedFragments_DiscardsQueueAndRestartsPrefetchAtTarget()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E", PrefetchFragments: 2));
        await output.WaitForPlayStartedAsync(1);
        // Con A sonando y la cola bloqueada, el productor alcanza a pregenerar B y C.
        await engine.WaitForStreamCreatedAsync("C").WaitAsync(SkipTestKit.Timeout);
        var oldGen = playback.CurrentStatus.SessionGeneration;
        var callsBeforeSkip = engine.CallsSnapshot().Length;

        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D", "WAV:E" }, output.PlayedSnapshot());
        var calls = engine.CallsSnapshot();
        Assert.Equal(3, callsBeforeSkip);
        Assert.Equal(new[] { "C", "D", "E" }, calls.Skip(callsBeforeSkip).Select(c => c.Text));
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
        Assert.Equal(6, engine.CreatedCount);

        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal(4, firstPlaying.FragmentStartIndex);

        // Los streams que quedaron en la cola vieja se liberaron: B nunca se reprodujo.
        Assert.DoesNotContain("WAV:B", output.PlayedSnapshot());
        Assert.Contains("B", engine.DisposedTextsSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipBackward_DuringPlayback_ReturnsExactlyToPreviousFragment()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 3 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(3);
        var playingC = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "C");
        var oldGen = playingC.SessionGeneration;

        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C", "WAV:B", "WAV:C", "WAV:D" },
            output.PlayedSnapshot());
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
        Assert.Equal(2, firstPlaying.FragmentStartIndex);
        Assert.Equal(1, firstPlaying.FragmentLength);
        Assert.DoesNotContain(recorder.Snapshot(),
            s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing && s.CurrentFragment < 1);
    }

    [Fact]
    public async Task Buffered_SkipBackward_DuringPause_LandsOnExactTarget()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        output.Position = TimeSpan.FromMilliseconds(400);
        var playingC = await recorder.WaitAsync(s =>
            s.SessionGeneration > 1 && s.State == PlaybackState.Playing && s.CurrentText == "C");

        await playback.PauseAsync().WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(2, paused.CurrentFragment);
        Assert.Equal("C", paused.CurrentText);
        Assert.Equal(TimeSpan.FromMilliseconds(400), paused.Position);
        var pausedGen = paused.SessionGeneration;
        // La pausa es una transición de la misma sesión; el salto sí abre una nueva.
        Assert.Equal(playingC.SessionGeneration, pausedGen);

        await playback.SkipAsync(-2).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:A", "WAV:B", "WAV:C", "WAV:D" },
            output.PlayedSnapshot());
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > pausedGen && s.State == PlaybackState.Playing);
        Assert.Equal(0, firstPlaying.CurrentFragment);
        Assert.Equal("A", firstPlaying.CurrentText);
        Assert.DoesNotContain(recorder.Snapshot(),
            s => s.SessionGeneration > pausedGen && s.State == PlaybackState.Paused);
    }

    [Fact]
    public async Task Buffered_SkipBackward_FromLastFragment_ReturnsPrevious()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C"));
        await output.WaitForPlayStartedAsync(1);
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingLast = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "C");
        Assert.Equal(2, playingLast.CurrentFragment);

        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:B", "WAV:C" }, output.PlayedSnapshot());
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingLast.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
        Assert.Equal(PlaybackState.Completed, playback.State);
    }

    [Fact]
    public async Task Buffered_SkipBackward_WithPendingSynthesis_CancelsPendingAndRestartsAtTarget()
    {
        var engine = new ScriptedSpeechEngine
        {
            Gate = (text, occurrence, ct) =>
                text == "E" && occurrence == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E"));
        await output.WaitForPlayStartedAsync(1);
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        await engine.WaitForSynthesisStartAsync("E").WaitAsync(SkipTestKit.Timeout);
        var playingC = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "C");
        var genBeforeBack = playingC.SessionGeneration;

        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:B", "WAV:C", "WAV:D", "WAV:E" },
            output.PlayedSnapshot());
        var eCalls = engine.CallsSnapshot().Where(c => c.Text == "E").ToArray();
        Assert.Equal(2, eCalls.Length);
        Assert.True(eCalls[0].Token.IsCancellationRequested);
        Assert.False(eCalls[1].Token.IsCancellationRequested);
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > genBeforeBack && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
    }

    [Fact]
    public async Task Buffered_SkipParagraph_Forward_FromMiddleOfParagraph_GoesToFirstFragmentOfNextParagraph()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D|E§F|G"));
        await output.WaitForPlayStartedAsync(2);
        var playingB = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "B");
        Assert.Equal(0, playingB.CurrentParagraph);
        Assert.Equal(3, playingB.TotalParagraphs);
        Assert.Equal(2, playingB.FragmentStartIndex);

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C", "WAV:D", "WAV:E", "WAV:F", "WAV:G" },
            output.PlayedSnapshot());
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal("C", firstPlaying.CurrentText);
        Assert.Equal(1, firstPlaying.CurrentParagraph);
        Assert.Equal(3, firstPlaying.TotalParagraphs);
        Assert.Equal(4, firstPlaying.FragmentStartIndex);
        Assert.Equal(1, firstPlaying.FragmentLength);
    }

    [Fact]
    public async Task Buffered_SkipParagraph_MultiForward_ClampsAtLastParagraph_AndMultiBackwardClampsAtFirst()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D|E§F|G"));
        await output.WaitForPlayStartedAsync(1);
        var gen1 = playback.CurrentStatus.SessionGeneration;

        await playback.SkipParagraphAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingF = await recorder.WaitAsync(s =>
            s.SessionGeneration > gen1 && s.State == PlaybackState.Playing && s.CurrentText == "F");
        Assert.Equal(5, playingF.CurrentFragment);
        Assert.Equal(2, playingF.CurrentParagraph);
        Assert.Equal(10, playingF.FragmentStartIndex);
        Assert.Equal(3, playingF.TotalParagraphs);
        var gen2 = playingF.SessionGeneration;

        // Saltar más allá del último párrafo no tiene efecto ni reinicia la sesión.
        var statusesBefore = recorder.Snapshot().Length;
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(9).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(statusesBefore, recorder.Snapshot().Length);
        Assert.Equal(gen2, playback.CurrentStatus.SessionGeneration);
        Assert.True(PlaybackStateMachine.IsActive(playback.State));
        Assert.Equal(new[] { "WAV:A", "WAV:F" }, output.PlayedSnapshot());

        // Retroceder más párrafos que los existentes cae en el inicio del documento.
        await playback.SkipParagraphAsync(-9).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var firstAfterBack = recorder.Snapshot()
            .First(s => s.SessionGeneration > gen2 && s.State == PlaybackState.Playing);
        Assert.Equal(0, firstAfterBack.CurrentFragment);
        Assert.Equal("A", firstAfterBack.CurrentText);
        Assert.Equal(0, firstAfterBack.CurrentParagraph);
        Assert.Equal(0, firstAfterBack.FragmentStartIndex);
        Assert.Equal(new[] { "WAV:A", "WAV:F", "WAV:A", "WAV:B", "WAV:C", "WAV:D", "WAV:E", "WAV:F", "WAV:G" },
            output.PlayedSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipParagraph_Backward_FromMiddle_GoesToStartOfCurrentParagraph()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 4 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D|E§F|G"));
        await output.WaitForPlayStartedAsync(4);
        var playingD = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "D");
        Assert.Equal(3, playingD.CurrentFragment);
        Assert.Equal(1, playingD.CurrentParagraph);

        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingD.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(2, firstPlaying.CurrentFragment);
        Assert.Equal("C", firstPlaying.CurrentText);
        Assert.Equal(1, firstPlaying.CurrentParagraph);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C", "WAV:D", "WAV:C", "WAV:D", "WAV:E", "WAV:F", "WAV:G" },
            output.PlayedSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipParagraph_Backward_FromFirstFragmentOfParagraph_GoesToPreviousParagraphStart()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D|E§F|G"));
        await output.WaitForPlayStartedAsync(1);
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingC = await recorder.WaitAsync(s =>
            s.SessionGeneration > 1 && s.State == PlaybackState.Playing && s.CurrentText == "C");
        Assert.Equal(2, playingC.CurrentFragment);
        Assert.Equal(1, playingC.CurrentParagraph);

        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingC.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(0, firstPlaying.CurrentFragment);
        Assert.Equal("A", firstPlaying.CurrentText);
        Assert.Equal(0, firstPlaying.CurrentParagraph);
        Assert.Equal(0, firstPlaying.FragmentStartIndex);
        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:A", "WAV:B", "WAV:C", "WAV:D", "WAV:E", "WAV:F", "WAV:G" },
            output.PlayedSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipParagraph_WithoutMetadata_FallsBackToFragmentSteps()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        var oldGen = playback.CurrentStatus.SessionGeneration;

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
        Assert.Equal(1, firstPlaying.CurrentParagraph);
        Assert.Equal(4, firstPlaying.TotalParagraphs);
    }

    [Fact]
    public async Task Buffered_SkipParagraph_ZeroDeltaAndWithoutActiveSession_AreNoOps()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(PlaybackState.Idle, playback.State);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D"));
        await output.WaitForPlayStartedAsync(1);
        var generation = playback.CurrentStatus.SessionGeneration;
        var playedBefore = output.PlayedSnapshot().Length;

        await playback.SkipParagraphAsync(0).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(generation, playback.CurrentStatus.SessionGeneration);
        Assert.Equal(playedBefore, output.PlayedSnapshot().Length);
        Assert.True(PlaybackStateMachine.IsActive(playback.State));

        await playback.StopAsync().WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(PlaybackState.Stopped, playback.State);
    }

    [Fact]
    public async Task Direct_SkipForward_NextFragment_PlaysFromTarget()
    {
        var engine = new ScriptedDirectEngine
        {
            Gate = (text, occurrence, ct) =>
                text == "A" && occurrence == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(SkipTestKit.Timeout);
        var oldGen = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "A", "B", "C", "D" }, engine.CallsSnapshot().Select(c => c.Text));
        Assert.Equal(new[] { "B", "C", "D" }, engine.CompletedSnapshot().Select(c => c.Text));
        Assert.True(engine.CallsSnapshot()[0].Token.IsCancellationRequested);
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > oldGen && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
        Assert.Equal(2, firstPlaying.FragmentStartIndex);
    }

    [Fact]
    public async Task Direct_SkipBackward_ReturnsExactlyToPreviousFragment()
    {
        var engine = new ScriptedDirectEngine
        {
            Gate = (text, occurrence, ct) =>
                (text == "A" && occurrence == 1) || (text == "C" && occurrence == 1)
                    ? HoldUntilCanceled(ct)
                    : Task.CompletedTask
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(SkipTestKit.Timeout);
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await engine.WaitForSpeakStartAsync("C").WaitAsync(SkipTestKit.Timeout);
        var playingC = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "C");

        await playback.SkipAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "A", "C", "B", "C", "D" }, engine.CallsSnapshot().Select(c => c.Text));
        Assert.Equal(new[] { "B", "C", "D" }, engine.CompletedSnapshot().Select(c => c.Text));
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingC.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, firstPlaying.CurrentFragment);
        Assert.Equal("B", firstPlaying.CurrentText);
        Assert.Equal(2, firstPlaying.FragmentStartIndex);
        Assert.Equal(1, firstPlaying.FragmentLength);
    }

    [Fact]
    public async Task Direct_SkipParagraph_ForwardAndBackward_LandOnParagraphStarts()
    {
        var engine = new ScriptedDirectEngine
        {
            Gate = (text, occurrence, ct) =>
                (text == "A" && occurrence == 1) || (text == "C" && occurrence == 1)
                    ? HoldUntilCanceled(ct)
                    : Task.CompletedTask
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B§C|D|E§F"));
        await engine.WaitForSpeakStartAsync("A").WaitAsync(SkipTestKit.Timeout);
        var gen1 = playback.CurrentStatus.SessionGeneration;

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await engine.WaitForSpeakStartAsync("C").WaitAsync(SkipTestKit.Timeout);
        var playingC = await recorder.WaitAsync(s =>
            s.SessionGeneration > gen1 && s.State == PlaybackState.Playing && s.CurrentText == "C");
        Assert.Equal(2, playingC.CurrentFragment);
        Assert.Equal(1, playingC.CurrentParagraph);
        Assert.Equal(3, playingC.TotalParagraphs);
        Assert.Equal(4, playingC.FragmentStartIndex);
        var gen2 = playingC.SessionGeneration;

        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        Assert.Equal(new[] { "A", "C", "A", "B", "C", "D", "E", "F" },
            engine.CallsSnapshot().Select(c => c.Text));
        var firstPlaying = recorder.Snapshot()
            .First(s => s.SessionGeneration > gen2 && s.State == PlaybackState.Playing);
        Assert.Equal(0, firstPlaying.CurrentFragment);
        Assert.Equal("A", firstPlaying.CurrentText);
        Assert.Equal(0, firstPlaying.CurrentParagraph);
        Assert.Equal(0, firstPlaying.FragmentStartIndex);
    }

    [Fact]
    public async Task Buffered_PauseAndResumeAfterSkip_ContinuesFromTarget()
    {
        var releaseTarget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = async (call, _, ct) =>
            {
                if (call == 1)
                    await HoldUntilCanceled(ct).ConfigureAwait(false);
                else if (call == 2)
                    await releaseTarget.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingC = await recorder.WaitAsync(s => s.State == PlaybackState.Playing && s.CurrentText == "C");

        await playback.PauseAsync().WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(2, paused.CurrentFragment);
        Assert.Equal("C", paused.CurrentText);

        await playback.ResumeAsync().WaitAsync(SkipTestKit.Timeout);
        var resumed = await recorder.WaitAsync(s =>
            s.SessionGeneration == playingC.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(2, resumed.CurrentFragment);
        releaseTarget.TrySetResult();

        await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
    }
}
