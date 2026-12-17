using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE B/C: precisión de la posición de lectura. Distingue fragmento, párrafo,
/// rango de caracteres en el texto hablado y posición/duración dentro del audio
/// sintetizado. Usa el segmentador lingüístico real y proveedores simulados.
/// </summary>
public class PlaybackSkipPositionTests
{
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    [Fact]
    public void LinguisticSegmenter_MultiParagraph_CompressesEmptyParagraphsAndPreservesRanges()
    {
        var segmenter = new LinguisticSegmenter();
        var text = "Primera frase con varias palabras para el primer párrafo.\n\n\n" +
                   "Segunda frase del segundo párrafo con más texto.\n \n" +
                   "Tercera frase.\n\n\n\n" +
                   "Cuarta frase final.";
        var segments = segmenter.Segment(text, 90);

        Assert.NotEmpty(segments);
        Assert.Equal(4, segments[0].ParagraphCount);
        Assert.Equal(4, segments.Select(s => s.ParagraphIndex).Distinct().Count());

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            Assert.Equal(i, segment.FragmentIndex);
            Assert.Equal(segments.Count, segment.FragmentCount);
            Assert.InRange(segment.StartIndex, 0, text.Length - 1);
            Assert.True(segment.Length > 0);
            Assert.Equal(segment.Length, segment.Text.Length);
            Assert.Equal(segment.Text, text.Substring(segment.StartIndex, segment.Length));
            Assert.InRange(segment.ParagraphIndex, 0, 3);
            if (i > 0)
            {
                Assert.True(segment.StartIndex > segments[i - 1].StartIndex);
                Assert.InRange(segment.ParagraphIndex - segments[i - 1].ParagraphIndex, 0, 1);
            }
        }

        Assert.Equal(0, segments[0].ParagraphIndex);
        Assert.Equal(3, segments[^1].ParagraphIndex);
    }

    [Fact]
    public void LinguisticSegmenter_PreservesAllNonWhitespaceContent_AndMonotonicOffsets()
    {
        var segmenter = new LinguisticSegmenter();
        var text = "  Hola,   mundo.\n\n\n  Segunda oración con una palabra larguísima: " +
                   new string('x', 130) + ".\n\nFin.";
        var segments = segmenter.Segment(text, 60);

        Assert.True(segments.Count >= 3);
        Assert.Equal(3, segments[0].ParagraphCount);
        Assert.Equal(2, segments[^1].ParagraphIndex);
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            Assert.Equal(segment.Text, text.Substring(segment.StartIndex, segment.Length));
            Assert.False(string.IsNullOrWhiteSpace(segment.Text));
            if (i > 0)
                Assert.True(segment.StartIndex >= segments[i - 1].StartIndex + segments[i - 1].Length);
        }

        static string NonWhitespace(string value) =>
            new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());

        Assert.Equal(NonWhitespace(text), NonWhitespace(string.Concat(segments.Select(s => s.Text))));
    }

    [Fact]
    public async Task Buffered_RealSegmenter_ParagraphSkips_ReportExactDocumentPositions()
    {
        const string text =
            "Uno dos tres cuatro cinco seis siete ocho nueve diez once doce trece catorce quince.\n\n" +
            "Alfa beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi.\n\n" +
            "Rojo verde azul amarillo naranja violeta negro blanco gris marrón rosa verde azul.";
        const int maxLength = 60;
        var segmenter = new LinguisticSegmenter();
        var segments = segmenter.Segment(text, maxLength);
        Assert.Equal(3, segments[0].ParagraphCount);
        for (var paragraph = 0; paragraph < 3; paragraph++)
            Assert.True(segments.Count(s => s.ParagraphIndex == paragraph) >= 2,
                $"El párrafo {paragraph} debe tener varios fragmentos para probar saltos a mitad.");

        int FirstOf(int paragraph) => Array.FindIndex(segments.ToArray(), s => s.ParagraphIndex == paragraph);
        var firstParagraph1 = FirstOf(1);

        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, segmenter);
        using var recorder = new StatusRecorder(playback);
        var request = new PlaybackRequest(text, MaxFragmentLength: maxLength);

        await playback.PlayAsync(request);
        await output.WaitForPlayStartedAsync(1);
        var playingFirst = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        void AssertMatchesSegment(PlaybackStatus status, int fragmentIndex)
        {
            var segment = segments[fragmentIndex];
            Assert.Equal(fragmentIndex, status.CurrentFragment);
            Assert.Equal(segments.Count, status.TotalFragments);
            Assert.Equal(segment.Text, status.CurrentText);
            Assert.Equal(segment.ParagraphIndex, status.CurrentParagraph);
            Assert.Equal(segment.ParagraphCount, status.TotalParagraphs);
            Assert.Equal(segment.StartIndex, status.FragmentStartIndex);
            Assert.Equal(segment.Length, status.FragmentLength);
            Assert.Equal(text.Substring(status.FragmentStartIndex, status.FragmentLength), status.CurrentText);
            Assert.Equal((double)(fragmentIndex + 1) / segments.Count, status.Fraction, 6);
        }

        AssertMatchesSegment(playingFirst, 0);

        // Avance de un párrafo desde el inicio: cae en el primer fragmento del párrafo 1.
        await playback.SkipParagraphAsync(1).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var playingSecond = await recorder.WaitAsync(s =>
            s.SessionGeneration > playingFirst.SessionGeneration && s.State == PlaybackState.Playing);
        AssertMatchesSegment(playingSecond, firstParagraph1);
        Assert.Equal("WAV:" + segments[firstParagraph1].Text, output.PlayedSnapshot()[1]);

        // Retroceso de un párrafo desde el inicio del párrafo 1: vuelve al inicio del documento.
        await playback.SkipParagraphAsync(-1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration > playingSecond.SessionGeneration)
            .ToArray();
        var finalPlaying = finalStatuses.Where(s => s.State == PlaybackState.Playing).ToArray();
        Assert.Equal(segments.Count, finalPlaying.Length);
        for (var i = 0; i < segments.Count; i++)
            AssertMatchesSegment(finalPlaying[i], i);
        Assert.Contains(finalStatuses, s => s.State == PlaybackState.Completed);

        var playedFinal = output.PlayedSnapshot().Skip(2).ToArray();
        Assert.Equal(segments.Select(s => "WAV:" + s.Text), playedFinal);
    }

    [Fact]
    public async Task Status_WithinFragmentAudioPosition_AndPausedFraction_AreConsistent()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            Duration = TimeSpan.FromSeconds(1.5),
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("Hola|mundo"));
        await output.WaitForPlayStartedAsync(1);
        var playing = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        Assert.Equal(0, playing.CurrentFragment);
        Assert.Equal("Hola", playing.CurrentText);
        Assert.Equal(0, playing.FragmentStartIndex);
        Assert.Equal(4, playing.FragmentLength);
        Assert.Equal(0.5, playing.Fraction);

        // Posición dentro del audio del fragmento sintetizado, informada por la salida.
        output.Position = TimeSpan.FromMilliseconds(330);
        await playback.PauseAsync().WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(TimeSpan.FromMilliseconds(330), paused.Position);
        Assert.Equal(TimeSpan.FromSeconds(1.5), paused.Duration);
        Assert.Equal(0, paused.CurrentFragment);
        Assert.Equal("Hola", paused.CurrentText);
        Assert.Equal(0, paused.FragmentStartIndex);
        Assert.Equal(4, paused.FragmentLength);
        Assert.Equal(0.5, paused.Fraction);

        var current = playback.CurrentStatus;
        Assert.Equal(PlaybackState.Paused, current.State);
        Assert.Equal(paused.CurrentFragment, current.CurrentFragment);
        Assert.Equal(paused.Position, current.Position);
        Assert.Equal(paused.Duration, current.Duration);
        Assert.Equal(paused.FragmentStartIndex, current.FragmentStartIndex);
        Assert.Equal(paused.FragmentLength, current.FragmentLength);

        // Saltar desde pausa reanuda en el fragmento siguiente con su propio rango.
        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var next = recorder.Snapshot()
            .First(s => s.SessionGeneration > paused.SessionGeneration && s.State == PlaybackState.Playing);
        Assert.Equal(1, next.CurrentFragment);
        Assert.Equal("mundo", next.CurrentText);
        Assert.Equal(5, next.FragmentStartIndex);
        Assert.Equal(5, next.FragmentLength);
        Assert.Equal(1.0, next.Fraction);
        Assert.Equal(TimeSpan.Zero, next.Position);
        Assert.Equal(TimeSpan.FromSeconds(1.5), next.Duration);
        Assert.Equal(new[] { "WAV:Hola", "WAV:mundo" }, output.PlayedSnapshot());
    }
}
