using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Un salto no debe volver a segmentar el documento completo: la sesión ya tiene
/// su segmentación y reiniciar desde el destino reutiliza exactamente esos mismos
/// fragmentos (mismo texto, mismo límite del proveedor). Antes de la corrección,
/// cada salto repetía <see cref="ITextSegmenter.Segment"/> sobre todo el texto,
/// coste O(documento) por salto.
/// </summary>
public class SkipResegmentationTests
{
    [Fact]
    public async Task Buffered_Skip_DoesNotResegment()
    {
        var segmenter = new CountingSegmenter(new ParagraphSegmenter());
        var output = new GatedAudioOutput();
        var firstPlayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlayGate = async (call, _, ct) =>
        {
            if (call != 1)
                return;
            firstPlayStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };

        await using var playback = new SpeechPlaybackEngine(
            new ScriptedSpeechEngine(), output, segmenter);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await firstPlayStarted.Task.WaitAsync(SkipTestKit.Timeout);

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.StopAsync().WaitAsync(SkipTestKit.Timeout);

        Assert.Equal(1, segmenter.Calls);
    }

    [Fact]
    public async Task Direct_Skip_DoesNotResegment()
    {
        var segmenter = new CountingSegmenter(new ParagraphSegmenter());
        var engine = new ScriptedDirectEngine();
        var firstSpeakStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Gate = async (_, occurrence, ct) =>
        {
            if (occurrence != 1)
                return;
            firstSpeakStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };

        await using var playback = new DirectSpeechPlaybackEngine(engine, segmenter);

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await firstSpeakStarted.Task.WaitAsync(SkipTestKit.Timeout);

        await playback.SkipAsync(1).WaitAsync(SkipTestKit.Timeout);
        await playback.StopAsync().WaitAsync(SkipTestKit.Timeout);

        Assert.Equal(1, segmenter.Calls);
    }

    /// <summary>Decorador que cuenta cuántas veces se segmenta el texto de la sesión.</summary>
    private sealed class CountingSegmenter : ITextSegmenter
    {
        private readonly ITextSegmenter _inner;
        private int _calls;

        public CountingSegmenter(ITextSegmenter inner) => _inner = inner;

        public int Calls => Volatile.Read(ref _calls);

        public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
        {
            Interlocked.Increment(ref _calls);
            return _inner.Segment(text, maxLength);
        }
    }
}
