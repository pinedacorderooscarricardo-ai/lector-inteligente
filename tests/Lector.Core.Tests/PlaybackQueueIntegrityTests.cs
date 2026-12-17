using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE E: integridad de la cola tras un salto. Los fragmentos ya preparados de
/// la sesión antigua se drenan y liberan sin reproducirse; la nueva sesión
/// sintetiza desde el destino, conserva el orden, no duplica ni pierde
/// fragmentos, no mezcla generaciones y finaliza en Completed. Proveedores y
/// salida simulados con compuertas deterministas.
/// </summary>
public class PlaybackQueueIntegrityTests
{
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    private static string[] PlayedAsText(GatedAudioOutput output) =>
        output.PlayedSnapshot().Select(s => s["WAV:".Length..]).ToArray();

    [Fact]
    public async Task Buffered_Skip_DrainsOldQueue_DisposesAllStreams_AndPlaysDestinationOrder()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);
        PlaybackRequest request = new("A|B|C|D|E|F", PrefetchFragments: 2);

        await playback.PlayAsync(request);
        await output.WaitForPlayStartedAsync(1);
        var initial = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        // Con la salida retenida en A, el productor ya preparó B y C y espera
        // capacidad: no debe haber sintetizado más allá de la ventana de prefetch.
        await engine.WaitForStreamCreatedAsync("B").WaitAsync(SkipTestKit.Timeout);
        await engine.WaitForStreamCreatedAsync("C").WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(new[] { "A", "B", "C" }, engine.CreatedTextsSnapshot());
        Assert.Equal(new[] { "WAV:A" }, output.PlayedSnapshot());

        // A(0) + 2 = C(2): B queda obsoleto en la cola antigua.
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > initial.SessionGeneration);

        // La sesión nueva arranca su prefetch en C y sigue el orden del documento.
        Assert.Equal(new[] { "A", "B", "C", "C", "D", "E", "F" }, engine.CreatedTextsSnapshot());
        Assert.Equal(new[] { "A", "C", "D", "E", "F" }, PlayedAsText(output));
        Assert.DoesNotContain("WAV:B", output.PlayedSnapshot());
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
        Assert.Equal(2, engine.DisposedTextsSnapshot().Count(t => t == "C"));
        Assert.Single(engine.DisposedTextsSnapshot(), t => t == "B");

        // Los estados Playing de la sesión final recorren el destino y el resto
        // una sola vez, en orden y con metadatos del documento.
        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration)
            .ToArray();
        var playing = finalStatuses.Where(s => s.State == PlaybackState.Playing).ToArray();
        Assert.Equal(new[] { 2, 3, 4, 5 }, playing.Select(s => s.CurrentFragment).ToArray());
        Assert.Equal(new[] { "C", "D", "E", "F" }, playing.Select(s => s.CurrentText).ToArray());
        Assert.Equal(new[] { 4, 6, 8, 10 }, playing.Select(s => s.FragmentStartIndex).ToArray());
        Assert.Single(finalStatuses, s => s.State == PlaybackState.Completed);
        Assert.DoesNotContain(playing, s => s.CurrentText == "B");

        // Las generaciones nunca retroceden: no hay estados de la sesión antigua
        // intercalados después de arrancar la nueva.
        var statuses = recorder.Snapshot();
        for (var i = 1; i < statuses.Length; i++)
            Assert.True(statuses[i].SessionGeneration >= statuses[i - 1].SessionGeneration);
        Assert.Contains(statuses, s =>
            s.SessionGeneration == initial.SessionGeneration && s.State == PlaybackState.Stopped);
    }

    [Fact]
    public async Task Buffered_SkipBackward_DiscardsPrefetchedFuture_AndReplaysTailOnceInOrder()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call is 1 or 2 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);
        PlaybackRequest request = new("A|B|C|D|E|F", PrefetchFragments: 2);

        await playback.PlayAsync(request);
        await output.WaitForPlayStartedAsync(1);
        var genA = (await recorder.WaitAsync(s => s.State == PlaybackState.Playing)).SessionGeneration;
        await engine.WaitForStreamCreatedAsync("C").WaitAsync(SkipTestKit.Timeout);

        // Salto a D(3): se descartan B y C de la cola antigua.
        await playback.SkipAsync(3).WaitAsync(SkipTestKit.Timeout);
        await output.WaitForPlayStartedAsync(2);
        var genD = await recorder.WaitAsync(s =>
            s.SessionGeneration > genA && s.State == PlaybackState.Playing);
        Assert.Equal(3, genD.CurrentFragment);
        Assert.Equal("D", genD.CurrentText);

        // D está retenido en la salida: la nueva ventana de prefetch prepara E y F.
        await engine.WaitForStreamCreatedAsync("F").WaitAsync(SkipTestKit.Timeout);
        Assert.Equal(new[] { "A", "B", "C", "D", "E", "F" }, engine.CreatedTextsSnapshot());
        Assert.Equal(new[] { "WAV:A", "WAV:D" }, output.PlayedSnapshot());

        // Retroceso D(3) - 2 = B(1): E y F ya preparados no suenan ni se mezclan.
        await playback.SkipAsync(-2).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > genD.SessionGeneration);

        Assert.Equal(new[] { "A", "D", "B", "C", "D", "E", "F" }, PlayedAsText(output));
        Assert.Equal(
            new[] { "A", "B", "C", "D", "E", "F", "B", "C", "D", "E", "F" },
            engine.CreatedTextsSnapshot());
        Assert.Equal(11, engine.CreatedCount);
        Assert.Equal(11, engine.DisposedCount);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration)
            .ToArray();
        var playing = finalStatuses.Where(s => s.State == PlaybackState.Playing).ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, playing.Select(s => s.CurrentFragment).ToArray());
        Assert.Equal(new[] { "B", "C", "D", "E", "F" }, playing.Select(s => s.CurrentText).ToArray());
        Assert.Equal(1, finalStatuses.Count(s => s.State == PlaybackState.Completed));

        // Cada generación reprodujo únicamente su propio tramo, sin duplicados.
        var byGeneration = recorder.Snapshot()
            .Where(s => s.State == PlaybackState.Playing)
            .GroupBy(s => s.SessionGeneration)
            .OrderBy(g => g.Key)
            .ToArray();
        Assert.Equal(3, byGeneration.Length);
        Assert.Equal(new[] { "A" }, byGeneration[0].Select(s => s.CurrentText).ToArray());
        Assert.Equal(new[] { "D" }, byGeneration[1].Select(s => s.CurrentText).ToArray());
        Assert.Equal(new[] { "B", "C", "D", "E", "F" },
            byGeneration[2].Select(s => s.CurrentText).ToArray());
    }

    [Fact]
    public async Task Buffered_SkipToLastFragment_CompletesSingleFragment_AndDropsPrefetchedTail()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);
        PlaybackRequest request = new("A|B|C|D", PrefetchFragments: 2);

        await playback.PlayAsync(request);
        await output.WaitForPlayStartedAsync(1);
        var initial = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        await engine.WaitForStreamCreatedAsync("C").WaitAsync(SkipTestKit.Timeout);

        await playback.SkipAsync(99).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > initial.SessionGeneration);

        Assert.Equal(new[] { "A", "D" }, PlayedAsText(output));
        Assert.Equal(new[] { "A", "B", "C", "D" }, engine.CreatedTextsSnapshot());
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);

        var finalStatuses = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration)
            .ToArray();
        var playing = Assert.Single(finalStatuses, s => s.State == PlaybackState.Playing);
        Assert.Equal(3, playing.CurrentFragment);
        Assert.Equal("D", playing.CurrentText);
        Assert.Equal(6, playing.FragmentStartIndex);
        Assert.Equal(1, playing.FragmentLength);
        Assert.Equal(3, playing.CurrentParagraph);
        Assert.Equal(4, playing.TotalParagraphs);
        Assert.Equal(1.0, playing.Fraction);
        // La sesión final solo contiene su arranque y el estado terminal.
        Assert.Single(finalStatuses, s => s.State == PlaybackState.Completed);
        Assert.DoesNotContain(finalStatuses, s =>
            s.State == PlaybackState.Playing && s.CurrentFragment != 3);
    }

    [Fact]
    public async Task Buffered_SkipFromPaused_DiscardsQueuedQueue_AndRestartsFromDestination()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (call, _, ct) => call == 1 ? HoldUntilCanceled(ct) : Task.CompletedTask
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new LegacyPipeSegmenter());
        using var recorder = new StatusRecorder(playback);
        PlaybackRequest request = new("A|B|C|D", PrefetchFragments: 2);

        await playback.PlayAsync(request);
        await output.WaitForPlayStartedAsync(1);
        await engine.WaitForStreamCreatedAsync("C").WaitAsync(SkipTestKit.Timeout);
        var playingA = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);

        await playback.PauseAsync().WaitAsync(SkipTestKit.Timeout);
        var paused = await recorder.WaitForStateAsync(PlaybackState.Paused);
        Assert.Equal(playingA.SessionGeneration, paused.SessionGeneration);
        Assert.Equal(0, paused.CurrentFragment);
        // LegacyPipeSegmenter no declara párrafos: cada fragmento cuenta como uno.
        Assert.Equal(4, paused.TotalParagraphs);

        // La pausa aún conserva en cola B y C; el salto debe descartarlas y
        // reanudar desde C (0 + 2) sin reproducir B.
        await playback.SkipAsync(2).WaitAsync(SkipTestKit.Timeout);
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);
        Assert.True(completed.SessionGeneration > paused.SessionGeneration);

        Assert.Equal(new[] { "A", "C", "D" }, PlayedAsText(output));
        Assert.Equal(new[] { "A", "B", "C", "C", "D" }, engine.CreatedTextsSnapshot());
        Assert.Equal(engine.CreatedCount, engine.DisposedCount);
        var finalPlaying = recorder.Snapshot()
            .Where(s => s.SessionGeneration == completed.SessionGeneration &&
                        s.State == PlaybackState.Playing)
            .ToArray();
        Assert.Equal(new[] { "C", "D" }, finalPlaying.Select(s => s.CurrentText).ToArray());
        Assert.Equal(new[] { 2, 3 }, finalPlaying.Select(s => s.CurrentFragment).ToArray());
    }
}
