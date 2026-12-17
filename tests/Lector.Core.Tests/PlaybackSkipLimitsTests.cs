using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE F: límites y casos extremos de la navegación. Documenta y verifica el
/// contrato: los índices nunca salen del documento, los destinos sin efecto no
/// reinician la sesión y los metadatos irregulares degradan sin romper.
/// </summary>
public class PlaybackSkipLimitsTests
{
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    [Fact]
    public async Task EmptyAndWhitespaceDocuments_LeaveZeroState_AndSkipIsNoOp()
    {
        var bufferedEngine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput();
        await using var buffered = new SpeechPlaybackEngine(bufferedEngine, output, new LinguisticSegmenter());
        using var bufferedRecorder = new StatusRecorder(buffered);

        foreach (var text in new[] { string.Empty, "   \n\n\t  " })
        {
            await buffered.PlayAsync(new PlaybackRequest(text));
            Assert.Equal(PlaybackState.Idle, buffered.State);
            AssertZeroPosition(buffered.CurrentStatus);

            await buffered.SkipAsync(5).WaitAsync(SkipTestKit.Timeout);
            await buffered.SkipAsync(-5).WaitAsync(SkipTestKit.Timeout);
            await buffered.SkipParagraphAsync(2).WaitAsync(SkipTestKit.Timeout);
            await buffered.SkipParagraphAsync(-2).WaitAsync(SkipTestKit.Timeout);
            Assert.Equal(PlaybackState.Idle, buffered.State);
            AssertZeroPosition(buffered.CurrentStatus);
        }

        Assert.Empty(output.PlayedSnapshot());
        Assert.Empty(bufferedEngine.CallsSnapshot());
        Assert.All(bufferedRecorder.Snapshot(), AssertZeroPosition);

        var directEngine = new ScriptedDirectEngine();
        await using var direct = new DirectSpeechPlaybackEngine(directEngine, new LinguisticSegmenter());
        using var directRecorder = new StatusRecorder(direct);

        foreach (var text in new[] { string.Empty, " \n\n " })
        {
            await direct.PlayAsync(new PlaybackRequest(text));
            Assert.Equal(PlaybackState.Idle, direct.State);
            AssertZeroPosition(direct.CurrentStatus);

            await direct.SkipAsync(5).WaitAsync(SkipTestKit.Timeout);
            await direct.SkipAsync(-5).WaitAsync(SkipTestKit.Timeout);
            await direct.SkipParagraphAsync(2).WaitAsync(SkipTestKit.Timeout);
            await direct.SkipParagraphAsync(-2).WaitAsync(SkipTestKit.Timeout);
            Assert.Equal(PlaybackState.Idle, direct.State);
            AssertZeroPosition(direct.CurrentStatus);
        }

        Assert.Empty(directEngine.CallsSnapshot());
        Assert.All(directRecorder.Snapshot(), AssertZeroPosition);
    }

    private static void AssertZeroPosition(PlaybackStatus status)
    {
        Assert.Equal(0, status.CurrentFragment);
        Assert.Equal(0, status.TotalFragments);
        Assert.Equal(0, status.TotalParagraphs);
        Assert.Equal(0, status.CurrentParagraph);
        Assert.Equal(0, status.FragmentStartIndex);
        Assert.Equal(0, status.FragmentLength);
        Assert.Equal(0, status.Fraction);
    }

    [Fact]
    public async Task SingleParagraph_ForwardParagraphSkipIsNoOp_BackwardGoesToParagraphStart()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        Assert.Equal(1, playingA.TotalParagraphs);
        Assert.Equal(0, playingA.CurrentParagraph);

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingB = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);
        Assert.Equal(0, playingB.CurrentParagraph);
        Assert.Equal(1, playingB.TotalParagraphs);

        // No hay párrafo posterior: no tiene efecto ni abre sesión nueva.
        var statusesBefore = recorder.Snapshot().Length;
        var genBefore = playback.CurrentStatus.SessionGeneration;
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(genBefore, playback.CurrentStatus.SessionGeneration);
        Assert.Equal(statusesBefore, recorder.Snapshot().Length);
        Assert.True(PlaybackStateMachine.IsActive(playback.State));
        Assert.Equal(new[] { "WAV:A", "WAV:B" }, output.PlayedSnapshot());

        // Retroceder desde mitad del único párrafo: primero va a su inicio.
        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > genBefore && s.State == PlaybackState.Playing);
        Assert.Equal(0, restarted.CurrentFragment);
        Assert.Equal("A", restarted.CurrentText);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:A", "WAV:B", "WAV:C", "WAV:D" },
            output.PlayedSnapshot());

        // Tras completar, cualquier salto es no-op.
        var completedGen = playback.CurrentStatus.SessionGeneration;
        var completedCount = recorder.Snapshot().Length;
        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(PlaybackState.Completed, playback.State);
        Assert.Equal(completedGen, playback.CurrentStatus.SessionGeneration);
        Assert.Equal(completedCount, recorder.Snapshot().Length);
    }

    [Fact]
    public async Task EmptyParagraphs_AreNotDestinations()
    {
        const string text = "A§§§B";
        var segmenter = new ParagraphSegmenter();
        var segments = segmenter.Segment(text, 100);
        Assert.Equal(2, segments.Count);
        Assert.Equal(2, segments[0].ParagraphCount);
        Assert.Equal(0, segments[0].ParagraphIndex);
        Assert.Equal(1, segments[1].ParagraphIndex);
        Assert.Equal(4, segments[1].StartIndex);

        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput();
        // Tras el segundo salto dejamos completar: solo se retienen las llamadas 1 y 2.
        var gate = new PlayGateCounter();
        output.PlayGate = (_, _, ct) => gate.Next() <= 2
            ? HoldUntilCanceled(ct)
            : Task.CompletedTask;
        await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(text));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingB = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);
        Assert.Equal("B", playingB.CurrentText);
        Assert.Equal(1, playingB.CurrentParagraph);
        Assert.Equal(2, playingB.TotalParagraphs);
        Assert.Equal(4, playingB.FragmentStartIndex);
        Assert.Equal(1, playingB.FragmentLength);

        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(0, restarted.CurrentFragment);
        Assert.Equal("A", restarted.CurrentText);
        Assert.Equal(0, restarted.CurrentParagraph);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:A", "WAV:B" }, output.PlayedSnapshot());
    }

    [Fact]
    public async Task SingleCharacterFragments_AllSkipsStayWithinBounds_AndFallbackDegradesToFragments()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput();
        // Se retienen las cuatro primeras reproducciones para poder saltar sobre cada una.
        var gateState = new PlayGateCounter();
        output.PlayGate = (_, _, ct) => gateState.Next() <= 4 ? HoldUntilCanceled(ct) : Task.CompletedTask;
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D|E"));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        Assert.Equal(0, playingA.FragmentStartIndex);
        Assert.Equal(1, playingA.FragmentLength);

        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingC = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(2, playingC.CurrentFragment);
        Assert.Equal("C", playingC.CurrentText);
        Assert.Equal(4, playingC.FragmentStartIndex);
        Assert.Equal(1, playingC.FragmentLength);
        Assert.Equal(2, playingC.CurrentParagraph);
        Assert.Equal(5, playingC.TotalParagraphs);

        // Sin metadatos de párrafo, el salto por párrafo degrada a salto por fragmento.
        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(3);
        var playingB = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingC.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);
        Assert.Equal("B", playingB.CurrentText);
        Assert.Equal(2, playingB.FragmentStartIndex);

        // Saltos que exceden el documento se fijan al último y al primero.
        await playback.SkipAsync(999).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(4);
        var playingLast = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(4, playingLast.CurrentFragment);
        Assert.Equal("E", playingLast.CurrentText);
        Assert.Equal(8, playingLast.FragmentStartIndex);

        await playback.SkipAsync(-999).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingLast.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(0, restarted.CurrentFragment);
        Assert.Equal("A", restarted.CurrentText);

        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:B", "WAV:E", "WAV:A", "WAV:B", "WAV:C", "WAV:D", "WAV:E" },
            output.PlayedSnapshot());
        Assert.All(recorder.Snapshot(), s =>
        {
            Assert.InRange(s.CurrentFragment, 0, 4);
            Assert.InRange(s.CurrentParagraph, 0, 4);
            Assert.InRange(s.FragmentStartIndex, 0, 8);
            Assert.InRange(s.Fraction, 0.0, 1.0);
        });
    }

    private sealed class PlayGateCounter
    {
        private int _calls;
        public int Next() => Interlocked.Increment(ref _calls);
    }

    [Fact]
    public async Task ExtremeDeltas_ClampToLastAndFirst_WithoutIntegerOverflow()
    {
        // Motor con búfer: desde B(1), int.MaxValue debe llevar a D(3) y no
        // desbordar a negativo; desde D, int.MinValue debe llevar a A(0).
        var bufferedEngine = new ScriptedSpeechEngine();
        var bufferedOutput = new GatedAudioOutput();
        var bufferedGate = new PlayGateCounter();
        bufferedOutput.PlayGate = (_, _, ct) => bufferedGate.Next() <= 3
            ? HoldUntilCanceled(ct)
            : Task.CompletedTask;
        await using var buffered = new SpeechPlaybackEngine(
            bufferedEngine, bufferedOutput, new LegacyPipeSegmenter());
        using var bufferedRecorder = new StatusRecorder(buffered);

        await buffered.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await bufferedOutput.WaitForPlayStartedAsync(1);
        var playingA = await bufferedRecorder.WaitAsync(s => s.State == PlaybackState.Playing);

        await buffered.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await bufferedOutput.WaitForPlayStartedAsync(2);
        var playingB = await bufferedRecorder.WaitAsync(s =>
            s.SessionGeneration > playingA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);

        await buffered.SkipAsync(int.MaxValue).WaitAsync(SkipTestKit.Timeout);
        await bufferedOutput.WaitForPlayStartedAsync(3);
        var playingD = await bufferedRecorder.WaitAsync(s =>
            s.SessionGeneration > playingB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(3, playingD.CurrentFragment);
        Assert.Equal("D", playingD.CurrentText);
        Assert.Equal(3, playingD.CurrentParagraph);

        await buffered.SkipAsync(int.MinValue).WaitAsync(SkipTestKit.Timeout);
        await bufferedRecorder.WaitForStateAsync(PlaybackState.Completed);
        var restarted = bufferedRecorder.Snapshot()
            .First(s => s.SessionGeneration > playingD.SessionGeneration &&
                        s.State == PlaybackState.Playing);
        Assert.Equal(0, restarted.CurrentFragment);
        Assert.Equal("A", restarted.CurrentText);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:D", "WAV:A", "WAV:B", "WAV:C", "WAV:D" },
            bufferedOutput.PlayedSnapshot());

        // Motor directo: misma aritmética sin desbordes.
        var directEngine = new ScriptedDirectEngine
        {
            Gate = (text, occurrence, ct) =>
                (text, occurrence) is ("A", 1) or ("B", 1) or ("D", 1)
                    ? HoldUntilCanceled(ct)
                    : Task.CompletedTask
        };
        await using var direct = new DirectSpeechPlaybackEngine(
            directEngine, new LegacyPipeSegmenter());
        using var directRecorder = new StatusRecorder(direct);

        await direct.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await directEngine.WaitForSpeakStartAsync("A").WaitAsync(SkipTestKit.Timeout);
        var directA = await directRecorder.WaitAsync(s => s.State == PlaybackState.Playing);

        await direct.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await directEngine.WaitForSpeakStartAsync("B").WaitAsync(SkipTestKit.Timeout);
        var directB = await directRecorder.WaitAsync(s =>
            s.SessionGeneration > directA.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, directB.CurrentFragment);

        await direct.SkipAsync(int.MaxValue).WaitAsync(SkipTestKit.Timeout);
        await directEngine.WaitForSpeakStartAsync("D").WaitAsync(SkipTestKit.Timeout);
        var directD = await directRecorder.WaitAsync(s =>
            s.SessionGeneration > directB.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(3, directD.CurrentFragment);
        Assert.Equal("D", directD.CurrentText);

        await direct.SkipAsync(int.MinValue).WaitAsync(SkipTestKit.Timeout);
        await directRecorder.WaitForStateAsync(PlaybackState.Completed);
        var directFinalPlaying = directRecorder.Snapshot()
            .Where(s => s.SessionGeneration > directD.SessionGeneration &&
                        s.State == PlaybackState.Playing)
            .ToArray();
        Assert.Equal(new[] { "A", "B", "C", "D" },
            directFinalPlaying.Select(s => s.CurrentText).ToArray());
        Assert.Equal(new[] { "A", "B", "C", "D" },
            directEngine.CompletedSnapshot().Select(c => c.Text).ToArray());
        Assert.Equal(new[] { "A", "B", "D", "A", "B", "C", "D" },
            directEngine.CallsSnapshot().Select(c => c.Text).ToArray());
    }

    [Fact]
    public async Task LongDocument_SkipsBeyondSize_ClampToLastAndFirst_WithoutLosingOrDuplicatingFragments()
    {
        const int paragraphCount = 20;
        const int fragmentsPerParagraph = 6;
        var builder = new StringBuilder();
        for (var p = 0; p < paragraphCount; p++)
        {
            if (p > 0)
                builder.Append(ParagraphSegmenter.ParagraphSeparator);
            for (var f = 0; f < fragmentsPerParagraph; f++)
            {
                if (f > 0)
                    builder.Append(ParagraphSegmenter.FragmentSeparator);
                builder.Append($"p{p}f{f}");
            }
        }
        var text = builder.ToString();
        var segmenter = new ParagraphSegmenter();
        var segments = segmenter.Segment(text, 1000);
        const int total = paragraphCount * fragmentsPerParagraph;
        Assert.Equal(total, segments.Count);
        Assert.Equal(paragraphCount, segments[0].ParagraphCount);

        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(text));
        await output.WaitForPlayStartedAsync(1);
        var playingFirst = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        await playback.SkipAsync(99_999).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingLast = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingFirst.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(total - 1, playingLast.CurrentFragment);
        Assert.Equal(paragraphCount - 1, playingLast.CurrentParagraph);
        Assert.Equal(paragraphCount, playingLast.TotalParagraphs);
        Assert.Equal("p19f5", playingLast.CurrentText);
        Assert.Equal(text.Length - 5, playingLast.FragmentStartIndex);
        Assert.Equal(5, playingLast.FragmentLength);
        Assert.Equal(new[] { "WAV:p0f0", "WAV:p19f5" }, output.PlayedSnapshot());

        await playback.SkipAsync(-99_999).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration > playingLast.SessionGeneration)
            .ToArray();
        var finalPlaying = finalStatuses.Where(s => s.State == PlaybackState.Playing).ToArray();
        Assert.Equal(total, finalPlaying.Length);
        for (var i = 0; i < total; i++)
        {
            Assert.Equal(i, finalPlaying[i].CurrentFragment);
            Assert.Equal(segments[i].Text, finalPlaying[i].CurrentText);
            Assert.Equal(segments[i].StartIndex, finalPlaying[i].FragmentStartIndex);
            Assert.Equal(segments[i].ParagraphIndex, finalPlaying[i].CurrentParagraph);
        }
        Assert.Contains(finalStatuses, s => s.State == PlaybackState.Completed);
        Assert.Equal(total, finalPlaying.Select(s => s.CurrentFragment).Distinct().Count());

        var expectedFinalPlayback = segments.Select(s => "WAV:" + s.Text).ToArray();
        Assert.Equal(expectedFinalPlayback, output.PlayedSnapshot().Skip(2).ToArray());
        Assert.Equal(total + 2, output.PlayedSnapshot().Length);
    }

    [Fact]
    public void LinguisticSegmenter_VeryLongDocument_ProducesValidMonotonicSegments()
    {
        const int paragraphCount = 80;
        var builder = new StringBuilder();
        for (var i = 0; i < paragraphCount; i++)
        {
            if (i > 0)
                builder.Append("\n\n");
            builder.Append($"Párrafo número {i}. Contenido de prueba con varias palabras para segmentar correctamente.");
        }
        var text = builder.ToString();
        var segmenter = new LinguisticSegmenter();
        var segments = segmenter.Segment(text, 180);

        Assert.True(segments.Count >= paragraphCount);
        Assert.Equal(paragraphCount, segments[0].ParagraphCount);
        Assert.Equal(0, segments[0].ParagraphIndex);
        Assert.Equal(paragraphCount - 1, segments[^1].ParagraphIndex);
        Assert.Equal(paragraphCount, segments.Select(s => s.ParagraphIndex).Distinct().Count());
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            Assert.Equal(i, segment.FragmentIndex);
            Assert.Equal(segments.Count, segment.FragmentCount);
            Assert.InRange(segment.StartIndex, 0, text.Length - 1);
            Assert.True(segment.Length > 0);
            Assert.True(segment.StartIndex + segment.Length <= text.Length);
            Assert.Equal(segment.Text, text.Substring(segment.StartIndex, segment.Length));
            Assert.InRange(segment.ParagraphIndex, 0, paragraphCount - 1);
            if (i > 0)
                Assert.True(segment.ParagraphIndex >= segments[i - 1].ParagraphIndex);
        }
    }

    [Fact]
    public async Task IrregularParagraphMetadata_NeverProducesInvalidIndices()
    {
        const string text = "A|B|C|D";
        // Metadatos irregulares: los fragmentos existen, pero el párrafo 1 no
        // tiene ninguno (índices 0,0,2,2 con ParagraphCount=3).
        var segmenter = new IrregularSegmenter(p => p switch
        {
            0 => new TextSegment("A", 0, 1, 0, 4, 0, 3),
            1 => new TextSegment("B", 2, 1, 1, 4, 0, 3),
            2 => new TextSegment("C", 4, 1, 2, 4, 2, 3),
            _ => new TextSegment("D", 6, 1, 3, 4, 2, 3)
        });
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(text));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        Assert.Equal(0, playingA.CurrentFragment);
        Assert.Equal(0, playingA.CurrentParagraph);
        Assert.Equal(3, playingA.TotalParagraphs);

        // Un destino sin fragmentos (párrafo 1) no reinicia ni inventa índice.
        var genBefore = playingA.SessionGeneration;
        var statusesBefore = recorder.Snapshot().Length;
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(genBefore, playback.CurrentStatus.SessionGeneration);
        Assert.Equal(statusesBefore, recorder.Snapshot().Length);
        Assert.True(PlaybackStateMachine.IsActive(playback.State));

        // El párrafo 2 sí existe: salta a su primer fragmento (C, índice 2).
        await playback.SkipParagraphAsync(2).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingC = await recorder.WaitAsync(s =>
            s.SessionGeneration > genBefore && s.State == PlaybackState.Playing);
        Assert.Equal(2, playingC.CurrentFragment);
        Assert.Equal("C", playingC.CurrentText);
        Assert.Equal(2, playingC.CurrentParagraph);
        Assert.Equal(4, playingC.FragmentStartIndex);
        Assert.Equal(1, playingC.FragmentLength);

        // Retroceder dos párrafos desde el párrafo 2 cae en el párrafo 0 (A).
        await playback.SkipParagraphAsync(-2).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        var restarted = recorder.Snapshot()
            .First(s => s.SessionGeneration > playingC.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(0, restarted.CurrentFragment);
        Assert.Equal("A", restarted.CurrentText);
        Assert.Equal(0, restarted.CurrentParagraph);
        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:A", "WAV:B", "WAV:C", "WAV:D" },
            output.PlayedSnapshot());
        Assert.All(recorder.Snapshot(), s =>
        {
            Assert.InRange(s.CurrentFragment, 0, 3);
            Assert.InRange(s.FragmentStartIndex, 0, 6);
            Assert.True(s.FragmentStartIndex + s.FragmentLength <= text.Length);
        });
    }

    [Fact]
    public async Task NegativeOrDanglingParagraphMetadata_FallsBackSafely()
    {
        const string text = "A|B|C";
        // Metadatos incoherentes (índice -1): el salto por párrafo no encuentra
        // destino y se convierte en no-op; el salto por fragmento sigue operando.
        var segmenter = new IrregularSegmenter(i => new TextSegment(
            ((char)('A' + i)).ToString(), i * 2, 1, i, 3, -1, 2), count: 3);
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(text));
        await output.WaitForPlayStartedAsync(1);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        var gen = playingA.SessionGeneration;

        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(gen, playback.CurrentStatus.SessionGeneration);
        Assert.True(PlaybackStateMachine.IsActive(playback.State));

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);
        var playingB = recorder.Snapshot()
            .First(s => s.SessionGeneration > gen && s.State == PlaybackState.Playing);
        Assert.Equal(1, playingB.CurrentFragment);
        Assert.Equal("B", playingB.CurrentText);
        Assert.Equal(2, playingB.FragmentStartIndex);
        Assert.Equal(-1, playingB.CurrentParagraph);
        Assert.Equal(new[] { "WAV:A", "WAV:B", "WAV:C" }, output.PlayedSnapshot());
    }

    [Fact]
    public async Task Property_RandomFragmentAndParagraphSkips_KeepPositionInsideDocument()
    {
        var random = new Random(20261216);
        for (var document = 0; document < 6; document++)
        {
            var paragraphs = 1 + random.Next(1, 5);
            var builder = new StringBuilder();
            for (var p = 0; p < paragraphs; p++)
            {
                if (p > 0)
                    builder.Append(ParagraphSegmenter.ParagraphSeparator);
                var fragments = 1 + random.Next(1, 5);
                for (var f = 0; f < fragments; f++)
                {
                    if (f > 0)
                        builder.Append(ParagraphSegmenter.FragmentSeparator);
                    builder.Append($"d{document}p{p}f{f}");
                }
            }
            var text = builder.ToString();
            var segmenter = new ParagraphSegmenter();
            var segments = segmenter.Segment(text, 1000);

            var engine = new ScriptedSpeechEngine();
            var output = new GatedAudioOutput
            {
                PlayGate = (_, _, ct) => HoldUntilCanceled(ct)
            };
            await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
            using var recorder = new StatusRecorder(playback);

            await playback.PlayAsync(new PlaybackRequest(text, PrefetchFragments: 1));
            await output.WaitForPlayStartedAsync(1);
            var status = await recorder.WaitAsync(s =>
                s.State == PlaybackState.Playing && s.SessionGeneration > 0);
            AssertValid(status, segments, text);
            var current = status.CurrentFragment;

            for (var step = 0; step < 10; step++)
            {
                var paragraphSkip = random.Next(2) == 0;
                var delta = random.Next(-4, 5);
                var expected = paragraphSkip
                    ? ExpectedParagraphTarget(segments, current, delta)
                    : Math.Clamp(current + delta, 0, segments.Count - 1);
                var generationBefore = playback.CurrentStatus.SessionGeneration;
                var callsBefore = output.PlayCalls;

                if (paragraphSkip)
                    await playback.SkipParagraphAsync(delta).WaitAsync(SkipTestKit.Timeout);
                else
                    await playback.SkipAsync(delta).WaitAsync(SkipTestKit.Timeout);

                if (expected == current)
                {
                    Assert.Equal(generationBefore, playback.CurrentStatus.SessionGeneration);
                    Assert.Equal(callsBefore, output.PlayCalls);
                    Assert.True(PlaybackStateMachine.IsActive(playback.State));
                    continue;
                }

                await output.WaitForPlayStartedAsync(callsBefore + 1);
                status = await recorder.WaitAsync(s =>
                    s.SessionGeneration > generationBefore &&
                    s.State == PlaybackState.Playing &&
                    s.CurrentFragment == expected);
                current = expected;
                AssertValid(status, segments, text);
                Assert.Equal(expected, status.CurrentFragment);
            }

            await playback.StopAsync().WaitAsync(SkipTestKit.Timeout);
            Assert.Equal(PlaybackState.Stopped, playback.State);
            Assert.All(recorder.Snapshot(), s =>
            {
                Assert.InRange(s.CurrentFragment, 0, segments.Count - 1);
                Assert.InRange(s.Fraction, 0.0, 1.0);
            });
        }
    }

    private static int ExpectedParagraphTarget(IReadOnlyList<TextSegment> segments, int current, int delta)
    {
        if (delta == 0)
            return current;
        var currentParagraph = segments[current].ParagraphIndex;
        var paragraphCount = segments[current].ParagraphCount;
        int? FirstOf(int paragraph)
        {
            for (var i = 0; i < segments.Count; i++)
            {
                if (segments[i].ParagraphIndex == paragraph)
                    return i;
            }
            return null;
        }

        if (delta > 0)
        {
            var targetParagraph = Math.Min(currentParagraph + delta, paragraphCount - 1);
            if (targetParagraph <= currentParagraph)
                return current;
            return FirstOf(targetParagraph) ?? current;
        }

        var steps = -delta;
        int? target = null;
        var startOfCurrent = FirstOf(currentParagraph);
        if (startOfCurrent is int start && start != current)
        {
            target = start;
            steps--;
        }
        if (steps > 0)
            target = FirstOf(Math.Max(0, currentParagraph - steps));
        return target is int destination && destination != current ? destination : current;
    }

    private static void AssertValid(PlaybackStatus status, IReadOnlyList<TextSegment> segments, string text)
    {
        Assert.InRange(status.CurrentFragment, 0, segments.Count - 1);
        Assert.Equal(segments.Count, status.TotalFragments);
        var segment = segments[status.CurrentFragment];
        Assert.Equal(segment.Text, status.CurrentText);
        Assert.Equal(segment.ParagraphIndex, status.CurrentParagraph);
        Assert.Equal(segment.ParagraphCount, status.TotalParagraphs);
        Assert.Equal(segment.StartIndex, status.FragmentStartIndex);
        Assert.Equal(segment.Length, status.FragmentLength);
        Assert.InRange(status.FragmentStartIndex, 0, text.Length - 1);
        Assert.True(status.FragmentStartIndex + status.FragmentLength <= text.Length);
        Assert.Equal(text.Substring(status.FragmentStartIndex, status.FragmentLength), status.CurrentText);
        Assert.InRange(status.Fraction, 0.0, 1.0);
    }

    private sealed class IrregularSegmenter : ITextSegmenter
    {
        private readonly Func<int, TextSegment> _factory;
        private readonly int _count;

        public IrregularSegmenter(Func<int, TextSegment> factory, int count = 4)
        {
            _factory = factory;
            _count = count;
        }

        public IReadOnlyList<TextSegment> Segment(string text, int maxLength) =>
            Enumerable.Range(0, _count).Select(_factory).ToArray();
    }
}
