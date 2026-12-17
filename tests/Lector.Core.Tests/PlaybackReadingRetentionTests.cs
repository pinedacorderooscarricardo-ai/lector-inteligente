using System.Reflection;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Ciclo de vida de las referencias de sesión: al detener o finalizar una lectura
/// los motores no deben retener la petición ni el texto segmentado del documento.
/// Sin esta limpieza, un documento extenso quedaba referenciado por
/// <c>_activeRequest</c>/<c>_activeSegments</c> hasta la siguiente reproducción
/// (o hasta liberar el motor), porque al detener el <c>finally</c> del worker veía
/// la sesión ya intercambiada. Los campos son privados y se comprueban por
/// reflexión, como otras pruebas de invariantes internas del proyecto.
/// </summary>
public class PlaybackReadingRetentionTests
{
    private static readonly TimeSpan Timeout = SkipTestKit.Timeout;

    [Fact]
    public async Task Buffered_AfterCompletion_ReleasesRequestAndSegments()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("uno§dos|tres", MaxFragmentLength: 60));
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        await WaitForFieldNullAsync(playback, "_activeRequest");
        await WaitForFieldNullAsync(playback, "_activeSegments");
    }

    [Fact]
    public async Task Buffered_AfterStop_ReleasesRequestAndSegments()
    {
        var engine = new ScriptedSpeechEngine();
        var output = new GatedAudioOutput
        {
            PlayGate = (_, _, ct) => WaitUntilCanceledAsync(ct)
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new ParagraphSegmenter());

        await playback.PlayAsync(new PlaybackRequest("uno§dos|tres", MaxFragmentLength: 60));
        await output.WaitForPlayStartedAsync(1).WaitAsync(Timeout);

        // Durante la lectura los datos siguen disponibles para los saltos.
        Assert.NotNull(GetField(playback, "_activeRequest"));
        Assert.NotNull(GetField(playback, "_activeSegments"));

        await playback.StopAsync().WaitAsync(Timeout);

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.Null(GetField(playback, "_activeRequest"));
        Assert.Null(GetField(playback, "_activeSegments"));
    }

    [Fact]
    public async Task Direct_AfterCompletion_ReleasesRequestAndSegments()
    {
        var engine = new ScriptedDirectEngine();
        await using var playback = new DirectSpeechPlaybackEngine(engine, new ParagraphSegmenter());
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest("uno§dos|tres", MaxFragmentLength: 60));
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        await WaitForFieldNullAsync(playback, "_activeRequest");
        await WaitForFieldNullAsync(playback, "_activeSegments");
    }

    [Fact]
    public async Task Direct_AfterStop_ReleasesRequestAndSegments()
    {
        var engine = new ScriptedDirectEngine
        {
            Gate = (_, _, ct) => WaitUntilCanceledAsync(ct)
        };
        await using var playback = new DirectSpeechPlaybackEngine(engine, new ParagraphSegmenter());

        await playback.PlayAsync(new PlaybackRequest("uno§dos|tres", MaxFragmentLength: 60));
        await engine.WaitForSpeakStartAsync("uno").WaitAsync(Timeout);

        Assert.NotNull(GetField(playback, "_activeRequest"));
        Assert.NotNull(GetField(playback, "_activeSegments"));

        await playback.StopAsync().WaitAsync(Timeout);

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.Null(GetField(playback, "_activeRequest"));
        Assert.Null(GetField(playback, "_activeSegments"));
    }

    private static Task WaitUntilCanceledAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ct.Register(() => never.TrySetCanceled(ct));
        return AwaitAndDisposeAsync(never.Task, registration);

        static async Task AwaitAndDisposeAsync(Task task, CancellationTokenRegistration registration)
        {
            using (registration)
                await task.ConfigureAwait(false);
        }
    }

    private static object? GetField(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"No se encontró el campo {name} en {target.GetType().Name}.");
        return field.GetValue(target);
    }

    private static async Task WaitForFieldNullAsync(object target, string name)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (GetField(target, name) is not null)
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"El campo {name} sigue reteniendo la lectura anterior tras finalizar.");
            await Task.Delay(5);
        }
    }
}
