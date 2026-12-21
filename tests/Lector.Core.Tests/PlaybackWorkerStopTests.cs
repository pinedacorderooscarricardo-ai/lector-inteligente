using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// R-02: la espera al worker al detener está acotada. Si un proveedor ignora la
/// cancelación, el motor no se cuelga ni deja dos sesiones usando el sintetizador:
/// el worker queda en cuarentena y se rechazan lecturas nuevas hasta que termine.
/// </summary>
public class PlaybackWorkerStopTests
{
    [Fact]
    public async Task Stop_ConWorkerQueIgnoraLaCancelacion_AcotaLaEspera_YBloqueaNuevasLecturas()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeSegmenter())
        {
            WorkerStopTimeout = TimeSpan.FromMilliseconds(200)
        };

        var errors = new List<SpeechError>();
        playback.ErrorOccurred += (_, error) => { lock (errors) errors.Add(error); };

        var stuck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // El proveedor ignora el token a propósito: es el caso patológico de R-02.
        engine.Gate = (_, _, _) => stuck.Task;

        await playback.PlayAsync(new PlaybackRequest("A|B"));
        await engine.WaitForSynthesisStartAsync("A");

        var sw = Stopwatch.StartNew();
        await playback.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"La detención tardó {sw.Elapsed}.");
        lock (errors)
        {
            Assert.Contains(errors, e => e.Message.Contains("no terminó al detenerse",
                StringComparison.Ordinal));
        }

        // Con el worker abandonado no se permite una lectura nueva...
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(
            () => playback.PlayAsync(new PlaybackRequest("C")));
        Assert.Contains("aún se está cerrando", rejected.Message, StringComparison.Ordinal);

        // ...hasta que el worker termine de verdad.
        stuck.SetResult();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            try
            {
                await playback.PlayAsync(new PlaybackRequest("C"));
                break;
            }
            catch (InvalidOperationException)
            {
                await Task.Delay(20, timeout.Token);
            }
        }
        await WaitForStateAsync(playback, PlaybackState.Completed);
    }

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState state)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (playback.State != state)
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, cts.Token);
        }
    }

    /// <summary>Segmentador mínimo: un fragmento por tramo separado por '|'.</summary>
    private sealed class PipeSegmenter : ITextSegmenter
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
